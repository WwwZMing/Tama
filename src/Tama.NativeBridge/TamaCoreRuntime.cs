using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Tama.Core;
using Tama.Core.Contracts;
using Tama.Core.Exceptions;
using Tama.Core.Interfaces;
using Tama.Data.Database;
using Tama.Services;
using Tama.Services.Auth;
using Tama.Services.Sync;
using Tama.Services.WebAuthn;

namespace Tama.NativeBridge;

/// <summary>
/// 轻量无头核心运行时（供 Android 纯 Kotlin/Compose 宿主通过 JNI 调用）。
///
/// 设计原则：
///   · 不加载 Avalonia / 不启 IHost / 不启定时后台线程，保证 Android CredentialProviderService
///     和 AutofillService 冷启动毫秒级响应、零后台耗电；
///   · 离线写入队列由宿主按需调用 <c>sync/flush_pending</c>（解锁/回前台/写后/WorkManager）驱动消费；
///   · 每次业务调用独立开 DI Scope，满足 DbContext 线程安全（Android Binder 线程并发调用）；
///   · 生物识别回调可独立于 Initialize 注册（支持 Application.onCreate 阶段先挂回调再 init）。
/// </summary>
public static class TamaCoreRuntime
{
    private static readonly Lock s_gate = new();
    private static readonly SemaphoreSlim s_pendingSyncGate = new(1, 1);
    private static readonly NativeBiometricBridge s_biometric = new();
    private static ServiceProvider? s_provider;
    private static string? s_dataDir;

    public static unsafe void RegisterBiometricCallbacks(NativeBiometricCallbacks* callbacks)
        => s_biometric.Register(callbacks);

    public static int Initialize(string dataDir)
    {
        if (string.IsNullOrWhiteSpace(dataDir))
            return -1;

        lock (s_gate)
        {
            var normalized = Path.GetFullPath(dataDir);
            if (s_provider is not null && string.Equals(s_dataDir, normalized, StringComparison.Ordinal))
                return 0;

            ShutdownLocked();

            SqliteDatabaseBase.EnsureSqliteInitialized();
            AppPaths.SetDataDir(normalized);
            AppPaths.Initialize();

            var services = new ServiceCollection();
            services.AddSingleton<IBiometricService>(s_biometric);
            services.AddSingleton<IPasskeyPlatformService>(s_biometric);
            services.AddSingleton<INativePasskeyProviderService, NullNativePasskeyProviderService>();
            services.AddTamaServices();
            services.AddTamaDataStores();

            s_provider = services.BuildServiceProvider();
            s_dataDir = normalized;
            return 0;
        }
    }

    public static void Shutdown()
    {
        lock (s_gate)
        {
            ShutdownLocked();
        }
    }

    private static void ShutdownLocked()
    {
        if (s_provider is null) return;
        try
        {
            s_provider.GetService<IAuthSession>()?.Lock();
        }
        catch
        {
            // 忽略退出清理异常
        }
        try
        {
            s_provider.Dispose();
        }
        catch
        {
            // 忽略退出清理异常
        }
        s_provider = null;
        s_dataDir = null;
    }

    public static bool IsUnlocked
    {
        get
        {
            var provider = s_provider;
            return provider?.GetService<IAuthSession>()?.IsUnlocked == true;
        }
    }

    public static void Lock()
    {
        try
        {
            s_provider?.GetService<IAuthSession>()?.Lock();
        }
        catch
        {
            // 息屏/锁定路径绝不抛异常
        }
    }

    public static string InvokeSync(string method, string? paramsJson)
        => InvokeAsync(method, paramsJson).GetAwaiter().GetResult();

    public static async Task<string> InvokeAsync(string method, string? paramsJson)
    {
        if (string.Equals(method, "core/version", StringComparison.Ordinal))
        {
            return NativeJsonEnvelope.Ok(
                new NativeVersionResponse("1.0.0", "nativeaot", "sqlite3mc"),
                NativeBridgeJsonContext.Default.NativeVersionResponse);
        }

        if (string.Equals(method, "passkey/format_android_origin", StringComparison.Ordinal))
        {
            try
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, NativeBridgeJsonContext.Default.NativeFormatAndroidOriginRequest);
                var cert = Convert.FromBase64String(req.SigningCertBase64);
                var origin = WebAuthnCredentialJsonEngine.FormatAndroidApkOrigin(cert);
                return NativeJsonEnvelope.Ok(new NativeStringResponse(origin), NativeBridgeJsonContext.Default.NativeStringResponse);
            }
            catch (NativePasskeyEngineException ex)
            {
                return NativeJsonEnvelope.Error(ex.Message, ex.Code.ToString());
            }
            catch (Exception ex)
            {
                return NativeJsonEnvelope.Error(ex.Message, "InvalidParameter");
            }
        }

        if (string.Equals(method, "passkey/parse_create", StringComparison.Ordinal))
        {
            try
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, NativeBridgeJsonContext.Default.NativePasskeyParseCreateRequest);
                var parsed = WebAuthnCredentialJsonEngine.ParseCreateOptions(req.RequestJson, req.RequireChallenge, req.FallbackRpId);
                return NativeJsonEnvelope.Ok(
                    new NativePasskeyParseCreateResponse(parsed.RpId, parsed.RpName, parsed.UserName, parsed.UserDisplayName),
                    NativeBridgeJsonContext.Default.NativePasskeyParseCreateResponse);
            }
            catch (NativePasskeyEngineException ex)
            {
                return NativeJsonEnvelope.Error(ex.Message, ex.Code.ToString());
            }
        }

        if (string.Equals(method, "passkey/parse_get", StringComparison.Ordinal))
        {
            try
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, NativeBridgeJsonContext.Default.NativePasskeyParseGetRequest);
                var parsed = WebAuthnCredentialJsonEngine.ParseGetOptions(req.RequestJson, req.RequireChallenge, req.FallbackRpId);
                return NativeJsonEnvelope.Ok(
                    new NativePasskeyParseGetResponse(parsed.RpId),
                    NativeBridgeJsonContext.Default.NativePasskeyParseGetResponse);
            }
            catch (NativePasskeyEngineException ex)
            {
                return NativeJsonEnvelope.Error(ex.Message, ex.Code.ToString());
            }
        }

        var provider = s_provider;
        if (provider is null)
            return NativeJsonEnvelope.Error("Tama core runtime is not initialized. Call tama_init first.", "NotInitialized");

        try
        {
            using var scope = provider.CreateScope();
            var sp = scope.ServiceProvider;
            return await DispatchAsync(sp, method, paramsJson);
        }
        catch (NativePasskeyEngineException ex)
        {
            return NativeJsonEnvelope.Error(ex.Message, ex.Code.ToString());
        }
        catch (TamaException ex)
        {
            return NativeJsonEnvelope.Error(ex.Message, "TamaError");
        }
        catch (JsonException ex)
        {
            return NativeJsonEnvelope.Error($"Invalid JSON params: {ex.Message}", "InvalidJson");
        }
        catch (Exception ex)
        {
            return NativeJsonEnvelope.Error(ex.Message, "InternalError");
        }
    }

    private static async Task<string> DispatchAsync(IServiceProvider sp, string method, string? paramsJson)
    {
        var ctx = NativeBridgeJsonContext.Default;

        switch (method)
        {
            // ───────────────────── Auth & Unlock ─────────────────────
            case "auth/status":
            {
                var auth = sp.GetRequiredService<IAuthApi>();
                var res = await auth.Status();
                return NativeJsonEnvelope.Ok(res, ctx.AuthStatusResponse);
            }

            case "auth/setup":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.SetupRequest);
                var auth = sp.GetRequiredService<IAuthApi>();
                await auth.Setup(req);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "auth/unlock":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.UnlockRequest);
                var auth = sp.GetRequiredService<IAuthApi>();
                await auth.Unlock(req);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "auth/unlock_biometric":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeUnlockBiometricRequest);
                var vaultAccess = sp.GetRequiredService<VaultAccessService>();
                var ok = req.AlreadyVerified
                    ? await vaultAccess.UnlockWithVerifiedBiometricAsync()
                    : await vaultAccess.UnlockWithPasskey();
                return NativeJsonEnvelope.Ok(new NativeBoolResponse(ok), ctx.NativeBoolResponse);
            }

            case "auth/lock":
            {
                sp.GetRequiredService<IAuthApi>().Lock();
                return NativeJsonEnvelope.OkEmpty();
            }

            case "vault_access/status":
            {
                var api = sp.GetRequiredService<IVaultAccessApi>();
                var res = await api.Status();
                return NativeJsonEnvelope.Ok(res, ctx.VaultAccessStatus);
            }

            case "vault_access/configure_biometric":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.ConfigurePasskeyRequest);
                var api = sp.GetRequiredService<IVaultAccessApi>();
                await api.ConfigurePasskey(req);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "vault_access/clear_biometric":
            {
                sp.GetRequiredService<IVaultAccessApi>().ClearPasskey();
                return NativeJsonEnvelope.OkEmpty();
            }

            case "vault_access/set_passphrase":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.SetRecoveryPassphraseRequest);
                await sp.GetRequiredService<IVaultAccessApi>().SetRecoveryPassphrase(req);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "vault_access/clear_passphrase":
            {
                sp.GetRequiredService<IVaultAccessApi>().ClearRecoveryPassphrase();
                return NativeJsonEnvelope.OkEmpty();
            }

            case "vault_access/recover_passphrase":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.RecoverWithPassphraseRequest);
                await sp.GetRequiredService<IVaultAccessApi>().RecoverWithPassphrase(req);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "vault_access/create_recovery_kit":
            {
                var res = await sp.GetRequiredService<IVaultAccessApi>().CreateRecoveryKit();
                return NativeJsonEnvelope.Ok(res, ctx.RecoveryKitDto);
            }

            case "vault_access/commit_recovery_kit":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.CommitRecoveryKitRequest);
                await sp.GetRequiredService<IVaultAccessApi>().CommitRecoveryKit(req);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "vault_access/recover":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.RecoverVaultRequest);
                await sp.GetRequiredService<IVaultAccessApi>().Recover(req);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "vault_access/paired_devices":
            {
                var list = (await sp.GetRequiredService<IVaultAccessApi>().ListPairedTrustedDevices()).ToList();
                return NativeJsonEnvelope.Ok(list, ctx.ListPairedTrustedDevice);
            }

            case "vault_access/remove_paired_device":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeRemovePairedDeviceRequest);
                await sp.GetRequiredService<IVaultAccessApi>().RemovePairedTrustedDevice(
                    new PairedTrustedDeviceId(req.Id, (PairedTrustedDeviceSide)req.Side));
                return NativeJsonEnvelope.OkEmpty();
            }

            case "vault_access/create_pairing_offer":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.CreateTrustedDevicePairingOfferRequest);
                var res = await sp.GetRequiredService<IVaultAccessApi>().CreateTrustedDevicePairingOffer(req);
                return NativeJsonEnvelope.Ok(res, ctx.TrustedDevicePairingOffer);
            }

            case "vault_access/commit_pairing":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.CommitTrustedDevicePairingRequest);
                await sp.GetRequiredService<IVaultAccessApi>().CommitTrustedDevicePairing(req);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "vault_access/cancel_pairing":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeIdRequest);
                sp.GetRequiredService<IVaultAccessApi>().CancelTrustedDevicePairing(req.Id);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "vault_access/import_pairing":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.ImportTrustedDevicePairingRequest);
                var res = await sp.GetRequiredService<IVaultAccessApi>().ImportTrustedDevicePairing(req);
                return NativeJsonEnvelope.Ok(res, ctx.TrustedDeviceImportResult);
            }

            case "vault_access/read_login_request":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeQrPayloadRequest);
                var res = await sp.GetRequiredService<IVaultAccessApi>().ReadTrustedDeviceLoginRequest(req.QrPayload);
                return NativeJsonEnvelope.Ok(res, ctx.TrustedDeviceLoginPrompt);
            }

            case "vault_access/reveal_recovery_code":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeIdRequest);
                var res = await sp.GetRequiredService<IVaultAccessApi>().RevealTrustedDeviceRecoveryCode(req.Id);
                return NativeJsonEnvelope.Ok(res, ctx.TrustedDeviceRecoveryCode);
            }

            case "vault_access/unlock_trusted_code":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.UnlockWithTrustedDeviceCodeRequest);
                await sp.GetRequiredService<IVaultAccessApi>().UnlockWithTrustedDeviceCode(req);
                return NativeJsonEnvelope.OkEmpty();
            }

            // ───────────────────── Accounts & Cloud Sync ─────────────────────
            case "account/list":
            {
                var res = await sp.GetRequiredService<IAuthApi>().Accounts();
                return NativeJsonEnvelope.Ok(res, ctx.ListAccountSummaryDto);
            }

            case "account/login":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.LoginRequest);
                var res = await sp.GetRequiredService<IAuthApi>().Login(req);
                return NativeJsonEnvelope.Ok(res, ctx.BitwardenLoginResponse);
            }

            case "account/sync":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeAccountIdRequest);
                var res = await sp.GetRequiredService<IAuthApi>().SyncNow(req.AccountId);
                return NativeJsonEnvelope.Ok(res, ctx.VaultSyncResult);
            }

            case "sync/flush_pending":
            {
                if (!IsUnlocked)
                    return NativeJsonEnvelope.Ok(new NativePendingSyncResponse(0, 0, 0, Busy: false, Unlocked: false), ctx.NativePendingSyncResponse);

                if (!s_pendingSyncGate.Wait(0))
                    return NativeJsonEnvelope.Ok(new NativePendingSyncResponse(0, 0, 0, Busy: true, Unlocked: true), ctx.NativePendingSyncResponse);

                try
                {
                    var processor = sp.GetRequiredService<PendingSyncProcessor>();
                    var totalCiphers = 0;
                    var totalFolders = 0;
                    // 单次调用最多连跑 5 轮（每轮 BatchSize=10），避免离线批量编辑要等多次唤醒
                    for (var round = 0; round < 5; round++)
                    {
                        if (!IsUnlocked) break;
                        var outcome = await processor.RunOnceAsync();
                        totalCiphers += outcome.Ciphers;
                        totalFolders += outcome.Folders;
                        if (outcome.Total == 0) break;
                    }

                    return NativeJsonEnvelope.Ok(
                        new NativePendingSyncResponse(totalCiphers, totalFolders, totalCiphers + totalFolders, Busy: false, Unlocked: true),
                        ctx.NativePendingSyncResponse);
                }
                finally
                {
                    s_pendingSyncGate.Release();
                }
            }

            case "account/delete":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeAccountIdRequest);
                await sp.GetRequiredService<IAuthApi>().DeleteAccount(req.AccountId);
                return NativeJsonEnvelope.OkEmpty();
            }

            // ───────────────────── Passwords & TOTP ─────────────────────
            case "password/generate":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.PasswordGenerateRequest);
                var res = sp.GetRequiredService<IPasswordApi>().Generate(req);
                return NativeJsonEnvelope.Ok(res, ctx.PasswordGenerateResponse);
            }

            case "password/strength":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativePasswordStrengthRequest);
                var res = sp.GetRequiredService<IPasswordApi>().Strength(req.Password);
                return NativeJsonEnvelope.Ok(res, ctx.PasswordStrengthResponse);
            }

            case "password/totp":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeTotpRequest);
                var ts = req.Timestamp ?? sp.GetRequiredService<IClockApi>().UnixNow;
                var res = sp.GetRequiredService<IPasswordApi>().Totp(req.Secret, ts);
                return NativeJsonEnvelope.Ok(res, ctx.TotpNowResponse);
            }

            // ───────────────────── Watchtower ─────────────────────
            case "watchtower/report":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeWatchtowerRequest);
                if (req.ForceRefresh)
                {
                    var authDb = sp.GetRequiredService<AuthDbContext>();
                    await authDb.DeleteAllWatchtowerReportsAsync();
                }
                var res = await sp.GetRequiredService<IWatchtowerApi>().Report(req.AccountId);
                return NativeJsonEnvelope.Ok(res, ctx.WatchtowerReportResponse);
            }

            // ───────────────────── Export / Import / KeePass ─────────────────────
            case "vault/export_tama":
            {
                var res = sp.GetRequiredService<IVaultApi>().BuildExportPayload();
                return NativeJsonEnvelope.Ok(res, ctx.VaultExportPayload);
            }

            case "vault/export_bitwarden":
            {
                var res = sp.GetRequiredService<IVaultApi>().BuildBitwardenPayload();
                return NativeJsonEnvelope.Ok(res, ctx.VaultExportPayload);
            }

            case "vault/import_preview":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeBase64FileRequest);
                var bytes = Convert.FromBase64String(req.FileBase64);
                var res = sp.GetRequiredService<IVaultImportApi>().Preview(bytes);
                return NativeJsonEnvelope.Ok(res, ctx.VaultImportPreview);
            }

            case "vault/import_tama":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeImportTamaRequest);
                var bytes = Convert.FromBase64String(req.FileBase64);
                var res = await sp.GetRequiredService<IVaultImportApi>().Import(bytes, new VaultImportOptions
                {
                    ImportCiphers = req.ImportCiphers,
                    ImportPasskeys = req.ImportPasskeys,
                    RestoreFolders = req.RestoreFolders,
                    SkipDuplicates = req.SkipDuplicates,
                });
                return NativeJsonEnvelope.Ok(res, ctx.VaultImportResponse);
            }

            case "import/unified_preview":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeBase64FileRequest);
                var bytes = Convert.FromBase64String(req.FileBase64);
                var res = sp.GetRequiredService<IVaultImportApi>().PreviewUnified(bytes);
                return NativeJsonEnvelope.Ok(res, ctx.UnifiedImportPreview);
            }

            case "import/unified_execute":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeImportTamaRequest);
                var bytes = Convert.FromBase64String(req.FileBase64);
                var res = await sp.GetRequiredService<IVaultImportApi>().ImportUnified(bytes, new VaultImportOptions
                {
                    ImportCiphers = req.ImportCiphers,
                    ImportPasskeys = req.ImportPasskeys,
                    RestoreFolders = req.RestoreFolders,
                    SkipDuplicates = req.SkipDuplicates,
                });
                return NativeJsonEnvelope.Ok(res, ctx.VaultImportResponse);
            }

            case "import/kdbx_groups":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeKdbxRequest);
                var bytes = Convert.FromBase64String(req.FileBase64);
                var res = sp.GetRequiredService<IImportApi>().ParseGroups(bytes, req.Password);
                return NativeJsonEnvelope.Ok(res, ctx.ListKdbxGroupDto);
            }

            case "import/kdbx":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeKdbxRequest);
                var bytes = Convert.FromBase64String(req.FileBase64);
                var count = await sp.GetRequiredService<IImportApi>().Import(bytes, req.Password, req.Group);
                return NativeJsonEnvelope.Ok(new NativeCountResponse(count), ctx.NativeCountResponse);
            }

            // ───────────────────── Clock ─────────────────────
            case "clock/sync":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeClockSyncRequest);
                var snap = await sp.GetRequiredService<IClockApi>().SyncAsync(req.Force);
                return NativeJsonEnvelope.Ok(ToClockDto(snap), ctx.NativeClockSnapshotDto);
            }

            case "clock/last":
            {
                var snap = sp.GetRequiredService<IClockApi>().LastSnapshot;
                return snap is null
                    ? NativeJsonEnvelope.OkEmpty()
                    : NativeJsonEnvelope.Ok(ToClockDto(snap), ctx.NativeClockSnapshotDto);
            }

            // ───────────────────── Vault & Autofill ─────────────────────
            case "vault/search":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.CipherSearchRequest);
                var vault = sp.GetRequiredService<IVaultApi>();
                var res = await vault.Search(req);
                return NativeJsonEnvelope.Ok(res, ctx.CipherSearchResponse);
            }

            case "vault/get":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeIdRequest);
                var vault = sp.GetRequiredService<IVaultApi>();
                var res = await vault.Get(req.Id);
                return res is null
                    ? NativeJsonEnvelope.OkEmpty()
                    : NativeJsonEnvelope.Ok(res, ctx.CipherDto);
            }

            case "vault/create":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.CreateCipherRequest);
                var vault = sp.GetRequiredService<IVaultApi>();
                var res = await vault.Create(req);
                return NativeJsonEnvelope.Ok(res, ctx.CipherCreateResponse);
            }

            case "vault/update":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.UpdateCipherRequest);
                var vault = sp.GetRequiredService<IVaultApi>();
                await vault.Update(req);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "vault/set_favorite":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeSetFavoriteRequest);
                var vault = sp.GetRequiredService<IVaultApi>();
                await vault.SetFavorite(req.Id, req.Favorite);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "vault/delete":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeDeleteCipherRequest);
                var vault = sp.GetRequiredService<IVaultApi>();
                await vault.Delete(req.Id, req.SoftDelete);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "autofill/search":
            {
                if (!IsUnlocked)
                    return NativeJsonEnvelope.Ok(new List<NativeAutofillCredentialDto>(), ctx.ListNativeAutofillCredentialDto);

                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeAutofillSearchRequest);
                var limit = req.Limit <= 0 ? 3 : req.Limit;
                var vault = sp.GetRequiredService<IVaultApi>();
                var search = await vault.Search(new CipherSearchRequest
                {
                    Types = new List<int> { 1 },
                    Query = req.Query,
                });

                var matches = new List<NativeAutofillCredentialDto>();
                foreach (var item in search.Ciphers)
                {
                    if (item.Login is null) continue;
                    var full = await vault.Get(item.Id);
                    if (full?.Login is null
                        || string.IsNullOrEmpty(full.Login.Username)
                        || string.IsNullOrEmpty(full.Login.Password))
                        continue;

                    matches.Add(new NativeAutofillCredentialDto(
                        full.Id,
                        full.Name ?? "",
                        full.Login.Username,
                        full.Login.Password,
                        full.Login.Uris ?? new List<string>(),
                        full.Notes,
                        full.Favorite,
                        full.FolderId));
                    if (matches.Count >= limit) break;
                }

                return NativeJsonEnvelope.Ok(matches, ctx.ListNativeAutofillCredentialDto);
            }

            case "autofill/save":
            {
                if (!IsUnlocked)
                    return NativeJsonEnvelope.Error("Vault is locked", "Locked");

                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeAutofillSaveRequest);
                if (string.IsNullOrEmpty(req.Username) || string.IsNullOrEmpty(req.Password))
                    return NativeJsonEnvelope.Error("Username and password required", "InvalidParameter");

                var vault = sp.GetRequiredService<IVaultApi>();
                var search = await vault.Search(new CipherSearchRequest
                {
                    Types = new List<int> { 1 },
                    Query = req.Username,
                });

                CipherDto? existing = null;
                foreach (var item in search.Ciphers)
                {
                    if (string.Equals(item.Login?.Username, req.Username, StringComparison.OrdinalIgnoreCase))
                    {
                        existing = await vault.Get(item.Id);
                        if (existing is not null) break;
                    }
                }

                if (existing is not null)
                {
                    var uris = existing.Login?.Uris is { } u ? new List<string>(u) : new List<string>();
                    if (!string.IsNullOrEmpty(req.SearchKey)
                        && !uris.Any(x => string.Equals(x, req.SearchKey, StringComparison.OrdinalIgnoreCase)))
                    {
                        uris.Add(req.SearchKey);
                    }

                    await vault.Update(new UpdateCipherRequest
                    {
                        Id = existing.Id,
                        Type = 1,
                        Name = existing.Name,
                        Notes = existing.Notes,
                        Favorite = existing.Favorite,
                        FolderId = existing.FolderId,
                        Login = new CipherLoginRequest
                        {
                            Username = req.Username,
                            Password = req.Password,
                            Uris = uris,
                        },
                    });
                }
                else
                {
                    await vault.Create(new CreateCipherRequest
                    {
                        Type = 1,
                        Name = string.IsNullOrEmpty(req.SearchKey) ? req.Username : req.SearchKey,
                        Login = new CipherLoginRequest
                        {
                            Username = req.Username,
                            Password = req.Password,
                            Uris = !string.IsNullOrEmpty(req.SearchKey) ? new List<string> { req.SearchKey } : null,
                        },
                    });
                }

                return NativeJsonEnvelope.OkEmpty();
            }

            // ───────────────────── Folders ─────────────────────
            case "folder/list":
            {
                var api = sp.GetRequiredService<IFolderApi>();
                var res = await api.List();
                return NativeJsonEnvelope.Ok(res, ctx.ListFolderDto);
            }

            case "folder/create":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeFolderCreateRequest);
                var api = sp.GetRequiredService<IFolderApi>();
                var res = await api.Create(req.Name);
                return NativeJsonEnvelope.Ok(res, ctx.FolderCreateResponse);
            }

            case "folder/rename":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeFolderRenameRequest);
                var api = sp.GetRequiredService<IFolderApi>();
                await api.Rename(req.Id, req.Name);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "folder/delete":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeIdRequest);
                var api = sp.GetRequiredService<IFolderApi>();
                await api.Delete(req.Id);
                return NativeJsonEnvelope.OkEmpty();
            }

            // ───────────────────── Native Passkeys (Android 14+ Credential Manager) ─────────────────────
            case "passkey/list":
            {
                var api = sp.GetRequiredService<IPasskeyApi>();
                var res = await api.List();
                return NativeJsonEnvelope.Ok(res, ctx.ListPasskeyEntryDto);
            }

            case "passkey/delete":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativePasskeyDeleteRequest);
                var api = sp.GetRequiredService<IPasskeyApi>();
                await api.Delete(req.CredentialId);
                return NativeJsonEnvelope.OkEmpty();
            }

            case "passkey/adopt_synced":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeOptionalCredentialIdRequest);
                var res = await sp.GetRequiredService<IPasskeyApi>().AdoptSyncedPasskeys(req.CredentialId);
                return NativeJsonEnvelope.Ok(res, ctx.PasskeyImportResult);
            }

            case "passkey/import_bitwarden_json":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativeBase64FileRequest);
                var bytes = Convert.FromBase64String(req.FileBase64);
                var res = await sp.GetRequiredService<IPasskeyApi>().ImportFromBitwardenJson(bytes);
                return NativeJsonEnvelope.Ok(res, ctx.PasskeyImportResult);
            }

            case "passkey/count":
            {
                if (!IsUnlocked)
                    return NativeJsonEnvelope.Ok(new NativeCountResponse(-1), ctx.NativeCountResponse);
                var engine = sp.GetRequiredService<NativePasskeyEngine>();
                var items = await engine.ListSyncItemsAsync();
                return NativeJsonEnvelope.Ok(new NativeCountResponse(items.Count), ctx.NativeCountResponse);
            }

            case "passkey/begin_get":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativePasskeyBeginGetRequest);
                var parsed = WebAuthnCredentialJsonEngine.ParseBeginGetOptions(req.RequestJson, req.FallbackRpId);
                var engine = sp.GetRequiredService<NativePasskeyEngine>();
                var records = await engine.ListAssertionCandidatesAsync(parsed.RpId, parsed.AllowCredentialIds);
                var candidates = records.Select(r => new NativePasskeyCandidateDto(
                    r.CredentialId,
                    r.RpId,
                    string.IsNullOrWhiteSpace(r.RpName) ? r.RpId : r.RpName,
                    string.IsNullOrWhiteSpace(r.UserName) ? r.RpId : r.UserName)).ToList();
                return NativeJsonEnvelope.Ok(
                    new NativePasskeyBeginGetResponse(parsed.RpId, candidates),
                    ctx.NativePasskeyBeginGetResponse);
            }

            case "passkey/create_json":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativePasskeyCreateJsonRequest);
                byte[]? clientDataHash = string.IsNullOrEmpty(req.ClientDataHashBase64)
                    ? null
                    : Convert.FromBase64String(req.ClientDataHashBase64);
                var engine = sp.GetRequiredService<NativePasskeyEngine>();
                var responseJson = await WebAuthnCredentialJsonEngine.CreateCredentialJsonAsync(
                    engine,
                    req.RequestJson,
                    req.Origin,
                    req.AndroidPackageName,
                    clientDataHash);
                return NativeJsonEnvelope.Ok(
                    new NativePasskeyJsonResponse(responseJson),
                    ctx.NativePasskeyJsonResponse);
            }

            case "passkey/get_json":
            {
                var req = NativeJsonEnvelope.Deserialize(paramsJson, ctx.NativePasskeyGetJsonRequest);
                byte[]? clientDataHash = string.IsNullOrEmpty(req.ClientDataHashBase64)
                    ? null
                    : Convert.FromBase64String(req.ClientDataHashBase64);
                var engine = sp.GetRequiredService<NativePasskeyEngine>();
                var responseJson = await WebAuthnCredentialJsonEngine.GetAssertionJsonAsync(
                    engine,
                    req.RequestJson,
                    req.Origin,
                    req.AndroidPackageName,
                    clientDataHash,
                    req.SelectedCredentialId);
                return NativeJsonEnvelope.Ok(
                    new NativePasskeyJsonResponse(responseJson),
                    ctx.NativePasskeyJsonResponse);
            }

            default:
                return NativeJsonEnvelope.Error($"Unsupported method: {method}", "UnsupportedMethod");
        }
    }

    private static NativeClockSnapshotDto ToClockDto(ClockSyncSnapshot s) => new(
        s.NetworkUtc.ToString("o"),
        s.LocalUtc.ToString("o"),
        s.Skew.TotalSeconds,
        s.CheckedAt.ToString("o"),
        s.Sources,
        s.IsDrifted);
}
