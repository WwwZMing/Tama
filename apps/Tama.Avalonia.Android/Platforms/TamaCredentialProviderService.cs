using System.Runtime.Versioning;
using Android.App;
using Android.Content;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Runtime;
using AndroidX.Credentials.Exceptions;
using AndroidX.Credentials.Provider;
using Microsoft.Extensions.DependencyInjection;
using Tama.Core.Interfaces;
using Tama.Services.WebAuthn;

using AppResource = Tama.Avalonia.Android.Resource;
using TamaApp = Tama.Avalonia.App;

namespace Tama.Avalonia.Android.Platforms;

/// <summary>
/// Android 14+ 原生通行密钥（Passkey）提供程序服务。
///
/// 生命周期与安全边界：
///   · 系统在浏览器/应用发起 `navigator.credentials.create` 或 `get` 时绑定本服务；
///   · 创建请求（OnBeginCreateCredentialRequest）：返回 "Tama" 创建入口（PendingIntent 指向
///     <see cref="TamaCredentialProviderActivity"/>，用户点击后走生物识别/主密码验证再生成密钥）；
///   · 登录请求（OnBeginGetCredentialRequest）：
///       - 保险库已解锁 → 实时查询当前 rpId 下匹配的通行密钥并返回每条账号的 <see cref="PublicKeyCredentialEntry"/>；
///       - 保险库已锁定 → 返回 <see cref="AuthenticationAction"/>（“解锁 Tama 查看通行密钥”），
///         用户点击并解锁后即时返回匹配列表，无需退出当前页面。
/// </summary>
[SupportedOSPlatform("android34.0")]
[Service(
    Name = ServiceName,
    Label = "Tama 通行密钥",
    Icon = "@drawable/Icon",
    Permission = "android.permission.BIND_CREDENTIAL_PROVIDER_SERVICE",
    Exported = true)]
[IntentFilter(new[] { "android.service.credentials.CredentialProviderService" })]
[MetaData("android.credentials.provider", Resource = "@xml/credential_provider")]
public sealed class TamaCredentialProviderService : CredentialProviderService
{
    public const string ServiceName = "com.tama.app.TamaCredentialProviderService";

    private static int s_nextRequestCode = 4000;

    public override void OnBeginCreateCredentialRequest(
        BeginCreateCredentialRequest request,
        CancellationSignal cancellationSignal,
        IOutcomeReceiver callback)
    {
        try
        {
            if (request is not BeginCreatePublicKeyCredentialRequest createReq)
            {
                SendError(callback, new CreateCredentialUnsupportedException("Tama 仅支持通行密钥（PublicKeyCredential）"));
                return;
            }

            string? rpLabel = null;
            try
            {
                var fallbackHost = WebAuthnCredentialJsonEngine.TryExtractHost(
                    AndroidPrivilegedApps.TryGetWebOrigin(createReq.CallingAppInfo));
                var parsed = WebAuthnCredentialJsonEngine.ParseCreateOptions(
                    createReq.RequestJson,
                    requireChallenge: false,
                    fallbackRpId: fallbackHost);
                rpLabel = string.IsNullOrWhiteSpace(parsed.RpName) ? parsed.RpId : parsed.RpName;
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Could not pre-parse create requestJson for display metadata");
            }

            var pendingIntent = CreatePendingIntent(
                this,
                TamaCredentialProviderActivity.ActionCreatePasskey,
                credentialId: null);

            var entryBuilder = new CreateEntry.Builder("Tama", pendingIntent)
                .SetDescription(string.IsNullOrWhiteSpace(rpLabel) ? "保存通行密钥到 Tama 保险库" : $"保存到 Tama · {rpLabel}")
                .SetIcon(Icon.CreateWithResource(this, AppResource.Drawable.Icon)!);

            var unlockedCount = TryCountUnlockedPasskeys();
            if (unlockedCount.HasValue)
                entryBuilder.SetPublicKeyCredentialCount(unlockedCount.Value);

            var response = new BeginCreateCredentialResponse.Builder()
                .AddCreateEntry(entryBuilder.Build())
                .Build();

            callback.OnResult(response);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "OnBeginCreateCredentialRequest failed");
            SendError(callback, new CreateCredentialUnknownException("无法准备 Tama 通行密钥创建入口"));
        }
    }

    public override void OnBeginGetCredentialRequest(
        BeginGetCredentialRequest request,
        CancellationSignal cancellationSignal,
        IOutcomeReceiver callback)
    {
        try
        {
            var pkOptions = request.BeginGetCredentialOptions
                .OfType<BeginGetPublicKeyCredentialOption>()
                .ToList();

            if (pkOptions.Count == 0)
            {
                SendError(callback, new NoCredentialException("没有可处理的通行密钥请求"));
                return;
            }

            var env = TamaApp.HostEnvironment;
            var authSession = env?.Host.Services.GetService<IAuthSession>();
            if (authSession is null || !authSession.IsUnlocked)
            {
                // 保险库未解锁：向系统返回解锁操作项，用户在弹窗内点一下即可用指纹/主密码解锁并立即列出凭据
                var unlockIntent = CreatePendingIntent(
                    this,
                    TamaCredentialProviderActivity.ActionUnlockAndGet,
                    credentialId: null);

                var authAction = new AuthenticationAction("解锁 Tama 查看通行密钥", unlockIntent);
                var lockedResponse = new BeginGetCredentialResponse.Builder()
                    .AddAuthenticationAction(authAction)
                    .Build();

                callback.OnResult(lockedResponse);
                return;
            }

            var response = BuildUnlockedGetResponse(this, request);
            if (response.CredentialEntries.Count == 0)
            {
                SendError(callback, new NoCredentialException("Tama 中没有该站点的通行密钥"));
                return;
            }

            callback.OnResult(response);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "OnBeginGetCredentialRequest failed");
            SendError(callback, new GetCredentialUnknownException("查询 Tama 通行密钥失败"));
        }
    }

    public override void OnClearCredentialStateRequest(
        ProviderClearCredentialStateRequest request,
        CancellationSignal cancellationSignal,
        IOutcomeReceiver callback)
    {
        callback.OnResult(null);
    }

    /// <summary>
    /// 在保险库已解锁的前提下，为 <see cref="BeginGetCredentialRequest"/> 构建全部匹配的通行密钥候选条目。
    /// 被 <see cref="OnBeginGetCredentialRequest"/> 与解锁后的 <see cref="TamaCredentialProviderActivity"/> 共用。
    /// </summary>
    internal static BeginGetCredentialResponse BuildUnlockedGetResponse(
        Context context,
        BeginGetCredentialRequest request)
    {
        var responseBuilder = new BeginGetCredentialResponse.Builder();
        var env = TamaApp.HostEnvironment;
        if (env is null) return responseBuilder.Build();

        using var scope = env.Host.Services.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<NativePasskeyEngine>();
        var icon = Icon.CreateWithResource(context, AppResource.Drawable.Icon);

        var fallbackHost = WebAuthnCredentialJsonEngine.TryExtractHost(
            AndroidPrivilegedApps.TryGetWebOrigin(request.CallingAppInfo));

        foreach (var option in request.BeginGetCredentialOptions.OfType<BeginGetPublicKeyCredentialOption>())
        {
            ParsedBeginGetPasskeyOptions parsed;
            try
            {
                // Phase 1：Chromium（Chrome/Edge）出于隐私不在此阶段下发 challenge，必须走 ParseBeginGetOptions
                parsed = WebAuthnCredentialJsonEngine.ParseBeginGetOptions(option.RequestJson, fallbackHost);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Skipped invalid BeginGetPublicKeyCredentialOption JSON");
                continue;
            }

            var candidates = engine.ListAssertionCandidatesAsync(parsed.RpId, parsed.AllowCredentialIds)
                .GetAwaiter().GetResult();

            foreach (var record in candidates)
            {
                var userName = string.IsNullOrWhiteSpace(record.UserName) ? record.RpId : record.UserName;
                var displayName = string.IsNullOrWhiteSpace(record.RpName) ? record.RpId : record.RpName;
                var pendingIntent = CreatePendingIntent(
                    context,
                    TamaCredentialProviderActivity.ActionGetPasskey,
                    record.CredentialId);

                var entryBuilder = new PublicKeyCredentialEntry.Builder(
                        context,
                        userName,
                        pendingIntent,
                        option)
                    .SetDisplayName(displayName)
                    .SetAutoSelectAllowed(false);

                if (icon is not null)
                    entryBuilder.SetIcon(icon);

                responseBuilder.AddCredentialEntry(entryBuilder.Build());
            }
        }

        return responseBuilder.Build();
    }

    internal static PendingIntent CreatePendingIntent(Context context, string action, string? credentialId)
    {
        var intent = new Intent(context, typeof(TamaCredentialProviderActivity));
        intent.SetAction(action);
        if (!string.IsNullOrEmpty(credentialId))
            intent.PutExtra(TamaCredentialProviderActivity.ExtraCredentialId, credentialId);

        // ⚠ Android Credential Manager 强制要求 Mutable：系统会在用户点击条目时往这个 PendingIntent
        //   的 Intent 里注入真正的 ProviderCreateCredentialRequest / ProviderGetCredentialRequest。
        var requestCode = Interlocked.Increment(ref s_nextRequestCode);
        return PendingIntent.GetActivity(
            context,
            requestCode,
            intent,
            PendingIntentFlags.Mutable | PendingIntentFlags.UpdateCurrent)!;
    }

    private static void SendError(IOutcomeReceiver callback, Java.Lang.Throwable error)
    {
        // .NET for Android 中 Java.Lang.Throwable 继承自 System.Exception 而非 Java.Lang.Object，
        // 这里借用其 JNI peer handle 包装为 Java.Lang.Object 传入 IOutcomeReceiver.OnError（不转移所有权）。
        var peer = Java.Lang.Object.GetObject<Java.Lang.Object>(error.Handle, JniHandleOwnership.DoNotTransfer)!;
        callback.OnError(peer);
        GC.KeepAlive(error);
    }

    private static int? TryCountUnlockedPasskeys()
    {
        try
        {
            var env = TamaApp.HostEnvironment;
            if (env is null) return null;
            var auth = env.Host.Services.GetService<IAuthSession>();
            if (auth is null || !auth.IsUnlocked) return null;

            using var scope = env.Host.Services.CreateScope();
            var engine = scope.ServiceProvider.GetRequiredService<NativePasskeyEngine>();
            return engine.ListSyncItemsAsync().GetAwaiter().GetResult().Count;
        }
        catch
        {
            return null;
        }
    }
}
