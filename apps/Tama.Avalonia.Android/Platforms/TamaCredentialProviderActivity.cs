using System.Runtime.Versioning;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Text;
using Android.Widget;
using AndroidX.AppCompat.App;
using AndroidX.Credentials;
using AndroidX.Credentials.Exceptions;
using AndroidX.Credentials.Exceptions.DomErrors;
using AndroidX.Credentials.Exceptions.PublicKeyCredential;
using AndroidX.Credentials.Provider;
using Microsoft.Extensions.DependencyInjection;
using Tama.Core.Contracts;
using Tama.Core.Interfaces;
using Tama.Services.Auth;
using Tama.Services.WebAuthn;

using AlertDialog = AndroidX.AppCompat.App.AlertDialog;
using TamaApp = Tama.Avalonia.App;

namespace Tama.Avalonia.Android.Platforms;

/// <summary>
/// Android 14+ Credential Manager 透明授权 Activity（不启动 Avalonia 主界面）：
///   · <see cref="ActionCreatePasskey"/>：生物识别 / 主密码验证 → 解锁保险库 → 生成并持久化通行密钥 → 返回 RegistrationResponseJSON；
///   · <see cref="ActionUnlockAndGet"/>：生物识别 / 主密码解锁保险库 → 立即返回当前 rpId 匹配的通行密钥列表；
///   · <see cref="ActionGetPasskey"/>：用户验证（若刚经 Unlock 动作通过则复用 20 秒一次性 UV 令牌，避免连按两次指纹）→ 签名返回 AuthenticationResponseJSON。
/// </summary>
[SupportedOSPlatform("android34.0")]
[Activity(
    Name = "com.tama.app.TamaCredentialProviderActivity",
    Theme = "@style/Theme.Tama.CredentialDialog",
    Exported = false,
    ExcludeFromRecents = true,
    TaskAffinity = "")]
public sealed class TamaCredentialProviderActivity : AppCompatActivity
{
    public const string ActionCreatePasskey = "com.tama.app.credentials.ACTION_CREATE_PASSKEY";
    public const string ActionGetPasskey = "com.tama.app.credentials.ACTION_GET_PASSKEY";
    public const string ActionUnlockAndGet = "com.tama.app.credentials.ACTION_UNLOCK_AND_GET";
    public const string ExtraCredentialId = "com.tama.app.credentials.EXTRA_CREDENTIAL_ID";

    private static readonly object s_uvGate = new();
    private static string? s_recentUvPackage;
    private static long s_recentUvExpiresAtTicks;

    private bool _started;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        if (_started) return;
        _started = true;

        var action = Intent?.Action;
        // 延后到 DecorView 首帧 post，保证 Activity 已处于可承载 BiometricPrompt / AlertDialog 的状态
        var decor = Window?.DecorView;
        if (decor is not null)
            decor.Post(() => _ = RunFlowAsync(action));
        else
            _ = RunFlowAsync(action);
    }

    private async Task RunFlowAsync(string? action)
    {
        try
        {
            switch (action)
            {
                case ActionCreatePasskey:
                    await HandleCreatePasskeyAsync();
                    break;
                case ActionUnlockAndGet:
                    await HandleUnlockAndGetAsync();
                    break;
                case ActionGetPasskey:
                    await HandleGetPasskeyAsync();
                    break;
                default:
                    FinishCancelled();
                    break;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Unhandled error in TamaCredentialProviderActivity ({Action})", action);
            if (action == ActionCreatePasskey)
                FinishCreateError(new CreateCredentialUnknownException("处理通行密钥创建请求时发生意外错误"));
            else
                FinishGetError(new GetCredentialUnknownException("处理通行密钥请求时发生意外错误"));
        }
    }

    // ───────────────────────────── Create Passkey ─────────────────────────────

    private async Task HandleCreatePasskeyAsync()
    {
        var providerReq = PendingIntentHandler.RetrieveProviderCreateCredentialRequest(Intent!);
        if (providerReq is null || providerReq.CallingRequest is not CreatePublicKeyCredentialRequest createReq)
        {
            FinishCreateError(new CreateCredentialUnknownException("无效的通行密钥创建请求"));
            return;
        }

        var clientDataHash = createReq.GetClientDataHash();
        var fallbackHost = WebAuthnCredentialJsonEngine.TryExtractHost(
            AndroidPrivilegedApps.TryGetWebOrigin(providerReq.CallingAppInfo));

        ParsedCreatePasskeyOptions parsed;
        try
        {
            parsed = WebAuthnCredentialJsonEngine.ParseCreateOptions(
                createReq.RequestJson,
                requireChallenge: clientDataHash is not { Length: > 0 },
                fallbackRpId: fallbackHost);
        }
        catch (NativePasskeyEngineException ex)
        {
            FinishCreateError(MapCreateError(ex));
            return;
        }

        var subtitle = $"在 Tama 中为 {parsed.RpId} 保存通行密钥（{parsed.UserName}）";
        var (ok, cancelled, failReason) = await AuthenticateAndEnsureVaultUnlockedAsync(
            title: "创建通行密钥",
            subtitle: subtitle,
            callingPackage: null,
            allowFreshUvReuse: false);

        if (!ok)
        {
            FinishCreateError(cancelled
                ? new CreateCredentialCancellationException("已取消创建通行密钥")
                : new CreateCredentialUnknownException(failReason ?? "无法解锁 Tama 保险库"));
            return;
        }

        try
        {
            var env = TamaApplication.EnsureHostEnvironment();

            var (origin, androidPkg) = AndroidPrivilegedApps.ResolveOriginAndPackage(
                providerReq.CallingAppInfo,
                parsed.RpId,
                hasClientDataHash: clientDataHash is { Length: > 0 });

            using var scope = env.Host.Services.CreateScope();
            var engine = scope.ServiceProvider.GetRequiredService<NativePasskeyEngine>();
            var responseJson = await WebAuthnCredentialJsonEngine.CreateCredentialJsonAsync(
                engine,
                createReq.RequestJson,
                origin,
                androidPkg,
                clientDataHash);

            var resultIntent = new Intent();
            PendingIntentHandler.SetCreateCredentialResponse(
                resultIntent,
                new CreatePublicKeyCredentialResponse(responseJson));
            FinishWithResult(Result.Ok, resultIntent);
        }
        catch (NativePasskeyEngineException ex)
        {
            Serilog.Log.Warning("Android CreatePasskey engine error ({Code}): {Message}", ex.Code, ex.Message);
            FinishCreateError(MapCreateError(ex));
        }
    }

    // ───────────────────────────── Unlock & List Passkeys ─────────────────────────────

    private async Task HandleUnlockAndGetAsync()
    {
        var beginReq = PendingIntentHandler.RetrieveBeginGetCredentialRequest(Intent!);
        if (beginReq is null)
        {
            FinishGetError(new GetCredentialUnknownException("无效的通行密钥查询请求"));
            return;
        }

        var callingPkg = beginReq.CallingAppInfo?.PackageName;
        var (ok, cancelled, failReason) = await AuthenticateAndEnsureVaultUnlockedAsync(
            title: "解锁 Tama",
            subtitle: "验证身份以查看可用通行密钥",
            callingPackage: callingPkg,
            allowFreshUvReuse: false);

        if (!ok)
        {
            FinishGetError(cancelled
                ? new GetCredentialCancellationException("已取消解锁 Tama")
                : new GetCredentialUnknownException(failReason ?? "无法解锁 Tama 保险库"));
            return;
        }

        // 记录一次性 20 秒 UV 令牌：用户紧接着在系统底部面板点选某条通行密钥时无需连扫两次指纹
        RecordFreshUv(callingPkg);

        var response = TamaCredentialProviderService.BuildUnlockedGetResponse(this, beginReq);
        if (response.CredentialEntries.Count == 0)
        {
            FinishGetError(new NoCredentialException("Tama 中没有该站点的通行密钥"));
            return;
        }

        var resultIntent = new Intent();
        PendingIntentHandler.SetBeginGetCredentialResponse(resultIntent, response);
        FinishWithResult(Result.Ok, resultIntent);
    }

    // ───────────────────────────── Get Passkey Assertion ─────────────────────────────

    private async Task HandleGetPasskeyAsync()
    {
        var providerReq = PendingIntentHandler.RetrieveProviderGetCredentialRequest(Intent!);
        var getOpt = providerReq?.CredentialOptions.OfType<GetPublicKeyCredentialOption>().FirstOrDefault();
        if (providerReq is null || getOpt is null)
        {
            FinishGetError(new GetCredentialUnknownException("无效的通行密钥登录请求"));
            return;
        }

        var clientDataHash = getOpt.GetClientDataHash();
        var fallbackHost = WebAuthnCredentialJsonEngine.TryExtractHost(
            AndroidPrivilegedApps.TryGetWebOrigin(providerReq.CallingAppInfo));

        ParsedGetPasskeyOptions parsed;
        try
        {
            parsed = WebAuthnCredentialJsonEngine.ParseGetOptions(
                getOpt.RequestJson,
                requireChallenge: clientDataHash is not { Length: > 0 },
                fallbackRpId: fallbackHost);
        }
        catch (NativePasskeyEngineException ex)
        {
            FinishGetError(MapGetError(ex));
            return;
        }

        var selectedCredId = Intent?.GetStringExtra(ExtraCredentialId);
        var callingPkg = providerReq.CallingAppInfo.PackageName;
        var (ok, cancelled, failReason) = await AuthenticateAndEnsureVaultUnlockedAsync(
            title: "使用通行密钥登录",
            subtitle: $"验证身份以登录 {parsed.RpId}",
            callingPackage: callingPkg,
            allowFreshUvReuse: true);

        if (!ok)
        {
            FinishGetError(cancelled
                ? new GetCredentialCancellationException("已取消通行密钥验证")
                : new GetCredentialUnknownException(failReason ?? "无法解锁 Tama 保险库"));
            return;
        }

        try
        {
            var env = TamaApplication.EnsureHostEnvironment();

            var (origin, androidPkg) = AndroidPrivilegedApps.ResolveOriginAndPackage(
                providerReq.CallingAppInfo,
                parsed.RpId,
                hasClientDataHash: clientDataHash is { Length: > 0 });

            using var scope = env.Host.Services.CreateScope();
            var engine = scope.ServiceProvider.GetRequiredService<NativePasskeyEngine>();
            var responseJson = await WebAuthnCredentialJsonEngine.GetAssertionJsonAsync(
                engine,
                getOpt.RequestJson,
                origin,
                androidPkg,
                clientDataHash,
                selectedCredId);

            var resultIntent = new Intent();
            PendingIntentHandler.SetGetCredentialResponse(
                resultIntent,
                new GetCredentialResponse(new PublicKeyCredential(responseJson)));
            FinishWithResult(Result.Ok, resultIntent);
        }
        catch (NativePasskeyEngineException ex)
        {
            Serilog.Log.Warning("Android GetPasskey engine error ({Code}): {Message}", ex.Code, ex.Message);
            FinishGetError(MapGetError(ex));
        }
    }

    // ───────────────────────────── UV & Vault Unlock ─────────────────────────────

    private async Task<(bool Ok, bool Cancelled, string? Error)> AuthenticateAndEnsureVaultUnlockedAsync(
        string title,
        string subtitle,
        string? callingPackage,
        bool allowFreshUvReuse)
    {
        // 冷启动无头模式：首次需要解锁/验密时才按需初始化非 UI 的 AppHost，不加载 Avalonia UI
        var env = TamaApplication.EnsureHostEnvironment();

        var authSession = env.Host.Services.GetRequiredService<IAuthSession>();
        if (authSession.IsUnlocked && allowFreshUvReuse && TryConsumeFreshUv(callingPackage))
            return (true, false, null);

        var bioAvailable = BiometricHelper.IsAvailable(this);
        var bioConfigured = BiometricHelper.IsConfigured(this);

        // 1) 保险库已解锁：要求用户通过一次系统生物识别（若无生物识别硬件则放行已解锁会话前弹确认）
        if (authSession.IsUnlocked)
        {
            if (bioAvailable)
            {
                var verified = await BiometricPromptHelper.ShowOnActivityAsync(this, title, subtitle);
                return verified ? (true, false, null) : (false, true, null);
            }

            var confirmed = await ShowSimpleConfirmDialogAsync(title, subtitle);
            return confirmed ? (true, false, null) : (false, true, null);
        }

        // 2) 保险库未解锁且已配置生物识别解锁：一次 BiometricPrompt 同时完成 UV 与保险库解锁
        if (bioAvailable && bioConfigured)
        {
            var verified = await BiometricPromptHelper.ShowOnActivityAsync(this, title, subtitle);
            if (!verified)
                return (false, true, null);

            using var scope = env.Host.Services.CreateScope();
            var vaultAccess = scope.ServiceProvider.GetRequiredService<VaultAccessService>();
            var unlocked = await vaultAccess.UnlockWithVerifiedBiometricAsync();
            if (unlocked)
                return (true, false, null);

            // 生物识别缓存已失效（例如修改过主密码）：优雅降级为主密码输入框
        }

        // 3) 保险库未解锁且未配置生物识别：弹原生主密码对话框解锁
        return await PromptMasterPasswordAndUnlockAsync(title, subtitle, env.Host.Services);
    }

    private Task<(bool Ok, bool Cancelled, string? Error)> PromptMasterPasswordAndUnlockAsync(
        string title,
        string subtitle,
        IServiceProvider rootServices)
    {
        var tcs = new TaskCompletionSource<(bool, bool, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);

        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed)
            {
                tcs.TrySetResult((false, true, null));
                return;
            }

            var container = new LinearLayout(this) { Orientation = Orientation.Vertical };
            var pad = (int)(20 * (Resources?.DisplayMetrics?.Density ?? 2f));
            container.SetPadding(pad, pad / 2, pad, 0);

            var errorText = new TextView(this)
            {
                Visibility = global::Android.Views.ViewStates.Gone,
            };
            errorText.SetTextColor(global::Android.Graphics.Color.ParseColor("#E53935"));
            errorText.SetPadding(0, 0, 0, pad / 3);

            var input = new EditText(this)
            {
                Hint = "请输入 Tama 主密码",
                InputType = InputTypes.ClassText | InputTypes.TextVariationPassword,
            };
            input.SetSingleLine(true);

            container.AddView(errorText);
            container.AddView(input);

            var dialog = new AlertDialog.Builder(this)
                .SetTitle(title)!
                .SetMessage(subtitle)!
                .SetView(container)!
                .SetPositiveButton("解锁", (IDialogInterfaceOnClickListener?)null)!
                .SetNegativeButton("取消", (_, _) => tcs.TrySetResult((false, true, null)))!
                .SetOnCancelListener(new DialogCancelListener(() => tcs.TrySetResult((false, true, null))))!
                .Create()!;

            dialog.Show();

            var positiveBtn = dialog.GetButton((int)DialogButtonType.Positive);
            if (positiveBtn is not null)
            {
                positiveBtn.Click += async (_, _) =>
                {
                    var password = input.Text ?? "";
                    if (string.IsNullOrEmpty(password))
                    {
                        errorText.Text = "请输入主密码";
                        errorText.Visibility = global::Android.Views.ViewStates.Visible;
                        return;
                    }

                    positiveBtn.Enabled = false;
                    errorText.Visibility = global::Android.Views.ViewStates.Gone;

                    try
                    {
                        await Task.Run(async () =>
                        {
                            using var scope = rootServices.CreateScope();
                            var auth = scope.ServiceProvider.GetRequiredService<IAuthApi>();
                            await auth.Unlock(new UnlockRequest { Password = password });
                        });

                        dialog.Dismiss();
                        tcs.TrySetResult((true, false, null));
                    }
                    catch (Exception ex)
                    {
                        positiveBtn.Enabled = true;
                        errorText.Text = string.IsNullOrWhiteSpace(ex.Message) ? "主密码不正确" : ex.Message;
                        errorText.Visibility = global::Android.Views.ViewStates.Visible;
                    }
                };
            }
        });

        return tcs.Task;
    }

    private Task<bool> ShowSimpleConfirmDialogAsync(string title, string subtitle)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed)
            {
                tcs.TrySetResult(false);
                return;
            }

            new AlertDialog.Builder(this)
                .SetTitle(title)!
                .SetMessage(subtitle)!
                .SetPositiveButton("继续", (_, _) => tcs.TrySetResult(true))!
                .SetNegativeButton("取消", (_, _) => tcs.TrySetResult(false))!
                .SetOnCancelListener(new DialogCancelListener(() => tcs.TrySetResult(false)))!
                .Show();
        });
        return tcs.Task;
    }

    private static void RecordFreshUv(string? callingPackage)
    {
        lock (s_uvGate)
        {
            s_recentUvPackage = callingPackage ?? "";
            s_recentUvExpiresAtTicks = DateTime.UtcNow.AddSeconds(20).Ticks;
        }
    }

    private static bool TryConsumeFreshUv(string? callingPackage)
    {
        lock (s_uvGate)
        {
            var valid = DateTime.UtcNow.Ticks <= s_recentUvExpiresAtTicks
                        && string.Equals(s_recentUvPackage, callingPackage ?? "", StringComparison.Ordinal);
            s_recentUvPackage = null;
            s_recentUvExpiresAtTicks = 0;
            return valid;
        }
    }

    // ───────────────────────────── Result Helpers ─────────────────────────────

    private static CreateCredentialException MapCreateError(NativePasskeyEngineException ex) => ex.Code switch
    {
        NativePasskeyErrorCode.CredentialExists => new CreatePublicKeyCredentialDomException(new InvalidStateError(), ex.Message),
        NativePasskeyErrorCode.UnsupportedAlgorithm => new CreatePublicKeyCredentialDomException(new NotSupportedError(), ex.Message),
        NativePasskeyErrorCode.InvalidParameter => new CreatePublicKeyCredentialDomException(new DataError(), ex.Message),
        _ => new CreateCredentialUnknownException(ex.Message),
    };

    private static GetCredentialException MapGetError(NativePasskeyEngineException ex) => ex.Code switch
    {
        NativePasskeyErrorCode.CredentialNotFound => new NoCredentialException(ex.Message),
        NativePasskeyErrorCode.InvalidParameter => new GetPublicKeyCredentialDomException(new DataError(), ex.Message),
        _ => new GetCredentialUnknownException(ex.Message),
    };

    private void FinishCreateError(CreateCredentialException ex)
    {
        var resultIntent = new Intent();
        PendingIntentHandler.SetCreateCredentialException(resultIntent, ex);
        FinishWithResult(Result.Ok, resultIntent);
    }

    private void FinishGetError(GetCredentialException ex)
    {
        var resultIntent = new Intent();
        PendingIntentHandler.SetGetCredentialException(resultIntent, ex);
        FinishWithResult(Result.Ok, resultIntent);
    }

    private void FinishCancelled()
    {
        FinishWithResult(Result.Canceled, null);
    }

    private void FinishWithResult(Result resultCode, Intent? data)
    {
        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed) return;
            if (data is not null)
                SetResult(resultCode, data);
            else
                SetResult(resultCode);
            Finish();
        });
    }

    private sealed class DialogCancelListener(System.Action onCancel) : Java.Lang.Object, IDialogInterfaceOnCancelListener
    {
        public void OnCancel(IDialogInterface? dialog) => onCancel();
    }
}
