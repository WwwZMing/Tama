using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.ObjectModel;
using Tama.Avalonia.Services;
using Tama.Core;
using Tama.Core.Contracts;
using Tama.Core.Interfaces;

namespace Tama.Avalonia.ViewModels;

/// <summary>设置页：生物识别、数据备份、主题、系统时间（校时）、运行信息（含 GC）。</summary>
public partial class SettingsViewModel : PageViewModel
{
    private readonly AppSession _session;
    private readonly ThemeService _theme;
    private readonly AutoLockService _autoLock;
    private readonly ShellAccessor _shell;
    private readonly DialogService _dialogs;
    private readonly VaultIoService _io;
    private RecoveryKitDto? _pendingRecoveryKit;

    public SettingsViewModel(AppSession session, ThemeService theme, AutoLockService autoLock, ShellAccessor shell,
        DialogService dialogs, VaultIoService io)
    {
        _session = session;
        _theme = theme;
        _autoLock = autoLock;
        _shell = shell;
        _dialogs = dialogs;
        _io = io;
        _themeMode = theme.Current.ToString().ToLowerInvariant();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneralTab), nameof(IsSecurityTab), nameof(IsBackupTab), nameof(IsAboutTab))]
    private int _selectedTab;

    [ObservableProperty] private string _themeMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoLock1Min), nameof(IsAutoLock5Min), nameof(IsAutoLock15Min), nameof(IsAutoLock30Min), nameof(IsAutoLockNever), nameof(AutoLockSummary))]
    private int _autoLockMinutes = UiPrefs.AutoLockMinutes;

    [ObservableProperty] private bool _lockOnSystemLock = UiPrefs.LockOnSystemLock;
    [ObservableProperty] private string _clockStatus = "尚未校时";
    [ObservableProperty] private string? _clockSource;
    [ObservableProperty] private string _gcLabel = GcDiagnostics.Describe();
    [ObservableProperty] private string _version = typeof(SettingsViewModel).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public bool IsGeneralTab => SelectedTab == 0;
    public bool IsSecurityTab => SelectedTab == 1;
    public bool IsBackupTab => SelectedTab == 2;
    public bool IsAboutTab => SelectedTab == 3;

    [RelayCommand]
    private void SelectTab(string? tab)
    {
        if (int.TryParse(tab, out var index) && index is >= 0 and <= 3)
            SelectedTab = index;
    }

    public string DataDir => AppPaths.DataDir;
    public bool IsSystemTheme => ThemeMode == "system";
    public bool IsDarkTheme => ThemeMode == "dark";
    public bool IsLightTheme => ThemeMode == "light";

    public bool IsAutoLock1Min => AutoLockMinutes == 1;
    public bool IsAutoLock5Min => AutoLockMinutes == 5;
    public bool IsAutoLock15Min => AutoLockMinutes == 15;
    public bool IsAutoLock30Min => AutoLockMinutes == 30;
    public bool IsAutoLockNever => AutoLockMinutes == 0;
    public string AutoLockSummary => AutoLockMinutes == 0
        ? "已关闭无操作自动锁定（仍可手动或锁屏时锁定）"
        : $"无操作 {AutoLockMinutes} 分钟后自动锁定";

    partial void OnAutoLockMinutesChanged(int value)
    {
        UiPrefs.AutoLockMinutes = value;
        _autoLock.OnPreferenceChanged();
    }

    partial void OnLockOnSystemLockChanged(bool value) => UiPrefs.LockOnSystemLock = value;

    [RelayCommand] private void SetAutoLock1Min() => AutoLockMinutes = 1;
    [RelayCommand] private void SetAutoLock5Min() => AutoLockMinutes = 5;
    [RelayCommand] private void SetAutoLock15Min() => AutoLockMinutes = 15;
    [RelayCommand] private void SetAutoLock30Min() => AutoLockMinutes = 30;
    [RelayCommand] private void SetAutoLockNever() => AutoLockMinutes = 0;

    private IClockApi Clock => _session.Services.GetRequiredService<IClockApi>();
    private IAuthApi Auth => _session.Services.GetRequiredService<IAuthApi>();
    private IBiometricService Bio => _session.Services.GetRequiredService<IBiometricService>();
    private IVaultAccessApi Access => _session.Services.GetRequiredService<IVaultAccessApi>();

    public override async Task OnActivatedAsync()
    {
        // 侧栏底部也能切主题：每次进设置都跟当前实际值对齐，否则两个入口各说各的
        ThemeMode = _theme.Current.ToString().ToLowerInvariant();
        AutoLockMinutes = UiPrefs.AutoLockMinutes;
        LockOnSystemLock = UiPrefs.LockOnSystemLock;
        GcLabel = GcDiagnostics.Describe();
        await LoadClockAsync();
        await RefreshBioAsync();
    }

    // === 生物识别解锁（Windows Hello / 指纹）===
    //
    // 移植自 Blazor 版设置页那张卡片，**包括"保存前先校验主密码"这条约束**：
    // 存进去的就是加密后的主密码本身，存错一条的结果是"Hello 每次都验证成功、但永远解不开库"，
    // 而界面上只会显示"密码错误"——那种故障非常难自查。

    [ObservableProperty] private bool _bioAvailable;
    [ObservableProperty] private bool _bioConfigured;
    [ObservableProperty] private bool _bioBusy;
    [ObservableProperty] private bool _isSavingBio;
    [ObservableProperty] private string _bioPassword = "";
    [ObservableProperty] private string? _bioMessage;
    [ObservableProperty] private string? _bioError;
    [ObservableProperty] private bool _bioAutoPrompt = UiPrefs.AutoBioPrompt;
    [ObservableProperty] private bool _hasRecovery;
    [ObservableProperty] private bool _hasDeviceShare;
    [ObservableProperty] private DateTimeOffset? _recoveryCreatedAt;
    [ObservableProperty] private int _trustedDeviceCount;
    [ObservableProperty] private bool _isRecoveryBusy;
    [ObservableProperty] private string? _recoveryMessage;
    [ObservableProperty] private string? _recoveryError;
    [ObservableProperty] private bool _recoveryShare1Saved;
    [ObservableProperty] private bool _recoveryShare2Saved;
    [ObservableProperty] private bool _recoveryShare3Saved;
    [ObservableProperty] private bool _hasRecoveryPassphrase;
    [ObservableProperty] private DateTimeOffset? _recoveryPassphraseCreatedAt;
    [ObservableProperty] private bool _isEditingRecoveryPassphrase;
    [ObservableProperty] private string _recoveryPassphrase = "";
    [ObservableProperty] private string? _recoveryPassphraseMessage;
    [ObservableProperty] private string? _recoveryPassphraseError;
    [ObservableProperty] private int _offlineTrustedDeviceCount;
    [ObservableProperty] private int _savedTrustedDeviceLinkCount;
    [ObservableProperty] private string _savedTrustedDeviceLinkNames = "";
    [ObservableProperty] private bool _isEditingTrustedDevicePairing;
    [ObservableProperty] private Bitmap? _trustedDeviceQr;
    [ObservableProperty] private string _trustedDevicePairingCode = "";
    [ObservableProperty] private string _trustedDeviceMutualCode = "";
    [ObservableProperty] private string _trustedDeviceMutualCodeInput = "";
    [ObservableProperty] private string? _trustedDevicePairingMessage;
    [ObservableProperty] private string? _trustedDevicePairingError;
    [ObservableProperty] private bool _isTrustedDeviceCodeEntryFocused;

    private string _pendingTrustedDeviceOfferId = "";
    public ObservableCollection<PairedDeviceRow> PairedDevices { get; } = [];

    /// <summary>状态一行说完（手机上不占地方）。</summary>
    public string BioStatusLine => (BioAvailable, BioConfigured) switch
    {
        (false, _) => "平台不可用",
        (true, false) => "平台可用 · 未保存凭据",
        (true, true) => "平台可用 · 已保存凭据",
    };

    /// <summary>说明文案随状态变：不可用时解释为什么不落明文，可用时说明它会做什么。</summary>
    public string BioHint => BioAvailable
        ? "Passkey 只包装保险库密钥，不再缓存主密码；启用后可用 Windows Hello / 指纹代替主密码解锁。"
        : "当前环境读不到系统验证能力（未配置 Windows Hello、或平台实现为降级版）。此时不会保存任何凭据，更不会落明文主密码。";
    public string BioShortHint => BioAvailable
        ? "用系统验证包装保险库密钥，不保存主密码。"
        : "当前设备没有可用的系统验证能力。";
    public bool BioCanConfigure => BioAvailable && !BioConfigured;
    public string PasskeyActionText => BioConfigured ? "更新 Passkey" : "启用 Passkey";

    public bool HasPendingRecoveryKit => _pendingRecoveryKit is not null;
    public bool CanStartRecoveryKit => !HasPendingRecoveryKit && !IsRecoveryBusy;
    public bool RecoverySharesAllSaved => RecoveryShare1Saved && RecoveryShare2Saved && RecoveryShare3Saved;
    public int RecoverySavedCount =>
        (RecoveryShare1Saved ? 1 : 0) + (RecoveryShare2Saved ? 1 : 0) + (RecoveryShare3Saved ? 1 : 0);
    public string RecoveryProgressText => $"{RecoverySavedCount}/3 份已保存";
    public string RecoveryShare1State => RecoveryShare1Saved ? "已保存" : "待保存";
    public string RecoveryShare2State => RecoveryShare2Saved ? "已保存" : "待保存";
    public string RecoveryShare3State => RecoveryShare3Saved ? "已保存" : "待保存";
    public string RecoveryStatusLine => HasRecovery
        ? $"已启用 · 创建于 {RecoveryCreatedAt?.ToLocalTime():yyyy-MM-dd HH:mm}"
        : "未启用 · 忘记主密码时将无法恢复本地数据";
    public string RecoveryActionText => HasPendingRecoveryKit
        ? "正在保存三份份额"
        : HasRecovery
            ? "更新应急包"
            : "生成应急包";
    public string RecoveryPassphraseStatusLine => HasRecoveryPassphrase
        ? $"已设置 · {RecoveryPassphraseCreatedAt?.ToLocalTime():yyyy-MM-dd HH:mm}"
        : "未设置 · 可选择一段只属于自己的恢复口令";
    public string RecoveryPassphraseActionText =>
        HasRecoveryPassphrase ? "更换恢复口令" : "设置恢复口令";
    public string DeviceShareStatusLine => HasDeviceShare
        ? "当前设备已保存一份恢复份额"
        : "当前设备未保存恢复份额";
    public string TrustedDeviceLine => TrustedDeviceCount == 0
        ? "尚未登记本机解锁凭据"
        : $"已登记 {TrustedDeviceCount} 个本机解锁凭据";
    public string OfflineTrustedDeviceLine => OfflineTrustedDeviceCount == 0
        ? "本机作为来源：尚未授权其他扫码设备"
        : $"本机作为来源：已授权 {OfflineTrustedDeviceCount} 台扫码设备";
    public string TrustedDeviceLinkLine => SavedTrustedDeviceLinkCount == 0
        ? "本机作为恢复端：尚未保存其他设备的恢复码"
        : $"本机作为恢复端：已保存 {SavedTrustedDeviceLinkCount} 台来源设备 · {SavedTrustedDeviceLinkNames}";
    public bool HasOfflineTrustedDevices => OfflineTrustedDeviceCount > 0;
    public bool HasSavedTrustedDeviceLinks => SavedTrustedDeviceLinkCount > 0;
    public bool HasAnyTrustedDeviceRelationship =>
        HasOfflineTrustedDevices || HasSavedTrustedDeviceLinks;
    public bool HasPairedDevices => PairedDevices.Count > 0;
    public string PairedDeviceCountText => PairedDevices.Count == 0
        ? "未配对"
        : $"{PairedDevices.Count} 台设备";
    public bool CanCommitTrustedDevicePairing =>
        NormalizeMutualCode(TrustedDeviceMutualCodeInput).Length == 6 && !IsRecoveryBusy;
    public bool ShowTrustedDeviceQr =>
        TrustedDeviceQr is not null && !IsTrustedDeviceCodeEntryFocused;

    partial void OnBioAvailableChanged(bool value)
    {
        OnPropertyChanged(nameof(BioStatusLine));
        OnPropertyChanged(nameof(BioHint));
        OnPropertyChanged(nameof(BioShortHint));
        OnPropertyChanged(nameof(BioCanConfigure));
    }

    partial void OnBioConfiguredChanged(bool value)
    {
        OnPropertyChanged(nameof(BioStatusLine));
        OnPropertyChanged(nameof(BioCanConfigure));
        OnPropertyChanged(nameof(PasskeyActionText));
    }
    partial void OnBioAutoPromptChanged(bool value) => UiPrefs.AutoBioPrompt = value;
    partial void OnHasRecoveryChanged(bool value)
    {
        OnPropertyChanged(nameof(RecoveryStatusLine));
        OnPropertyChanged(nameof(RecoveryActionText));
    }

    partial void OnRecoveryCreatedAtChanged(DateTimeOffset? value) => OnPropertyChanged(nameof(RecoveryStatusLine));
    partial void OnIsRecoveryBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStartRecoveryKit));
        OnPropertyChanged(nameof(CanCommitTrustedDevicePairing));
    }
    partial void OnHasDeviceShareChanged(bool value) => OnPropertyChanged(nameof(DeviceShareStatusLine));
    partial void OnTrustedDeviceCountChanged(int value) => OnPropertyChanged(nameof(TrustedDeviceLine));
    partial void OnOfflineTrustedDeviceCountChanged(int value)
    {
        OnPropertyChanged(nameof(OfflineTrustedDeviceLine));
        OnPropertyChanged(nameof(HasOfflineTrustedDevices));
        OnPropertyChanged(nameof(HasAnyTrustedDeviceRelationship));
    }
    partial void OnSavedTrustedDeviceLinkCountChanged(int value)
    {
        OnPropertyChanged(nameof(TrustedDeviceLinkLine));
        OnPropertyChanged(nameof(HasSavedTrustedDeviceLinks));
        OnPropertyChanged(nameof(HasAnyTrustedDeviceRelationship));
    }
    partial void OnSavedTrustedDeviceLinkNamesChanged(string value) =>
        OnPropertyChanged(nameof(TrustedDeviceLinkLine));
    partial void OnTrustedDeviceMutualCodeInputChanged(string value) =>
        OnPropertyChanged(nameof(CanCommitTrustedDevicePairing));
    partial void OnTrustedDeviceQrChanged(Bitmap? value) =>
        OnPropertyChanged(nameof(ShowTrustedDeviceQr));
    partial void OnIsTrustedDeviceCodeEntryFocusedChanged(bool value) =>
        OnPropertyChanged(nameof(ShowTrustedDeviceQr));
    partial void OnHasRecoveryPassphraseChanged(bool value)
    {
        OnPropertyChanged(nameof(RecoveryPassphraseStatusLine));
        OnPropertyChanged(nameof(RecoveryPassphraseActionText));
    }
    partial void OnRecoveryPassphraseCreatedAtChanged(DateTimeOffset? value) =>
        OnPropertyChanged(nameof(RecoveryPassphraseStatusLine));

    partial void OnRecoveryShare1SavedChanged(bool value) => NotifyRecoveryProgress();
    partial void OnRecoveryShare2SavedChanged(bool value) => NotifyRecoveryProgress();
    partial void OnRecoveryShare3SavedChanged(bool value) => NotifyRecoveryProgress();

    private void NotifyRecoveryProgress()
    {
        OnPropertyChanged(nameof(RecoverySharesAllSaved));
        OnPropertyChanged(nameof(RecoverySavedCount));
        OnPropertyChanged(nameof(RecoveryProgressText));
        OnPropertyChanged(nameof(RecoveryShare1State));
        OnPropertyChanged(nameof(RecoveryShare2State));
        OnPropertyChanged(nameof(RecoveryShare3State));
    }

    private async Task RefreshBioAsync(bool clearMessages = true)
    {
        if (clearMessages)
        {
            BioMessage = null;
            BioError = null;
        }

        try
        {
            var access = await Task.Run(Access.Status);
            BioAvailable = access.PasskeyAvailable;
            BioConfigured = access.PasskeyConfigured;
            HasRecovery = access.HasRecovery;
            RecoveryCreatedAt = access.RecoveryCreatedAt;
            HasRecoveryPassphrase = access.HasRecoveryPassphrase;
            RecoveryPassphraseCreatedAt = access.RecoveryPassphraseCreatedAt;
            HasDeviceShare = access.HasDeviceShare;
            TrustedDeviceCount = access.TrustedDeviceCount;
            OfflineTrustedDeviceCount = access.OfflineTrustedDeviceCount;
            ApplyPairedDevices(await Access.ListPairedTrustedDevices());
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Read biometric status failed");
            BioAvailable = false;
            BioConfigured = false;
        }
    }

    /// <summary>
    /// 手机扫码导入完成后会由 Shell 立即调用。设置页可能正作为浮层背后的当前页，
    /// 不会再走一次 OnActivated，所以不能只依赖导航刷新。
    /// </summary>
    public async Task RefreshTrustedDevicesAsync()
    {
        try
        {
            ApplyPairedDevices(await Access.ListPairedTrustedDevices());
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Read trusted-device links failed");
        }
    }

    private void ApplyPairedDevices(IReadOnlyList<PairedTrustedDevice> devices)
    {
        OfflineTrustedDeviceCount = devices.Count(device =>
            device.Side == PairedTrustedDeviceSide.AuthorizedDevice);
        SavedTrustedDeviceLinkCount = devices.Count(device =>
            device.Side == PairedTrustedDeviceSide.SavedRecoveryLink);
        SavedTrustedDeviceLinkNames = string.Join("、", devices
            .Where(device => device.Side == PairedTrustedDeviceSide.SavedRecoveryLink)
            .Select(device => DisplayTrustedDeviceName(device.Name))
            .Distinct(StringComparer.Ordinal));

        PairedDevices.Clear();
        foreach (var device in devices)
        {
            PairedDevices.Add(new PairedDeviceRow(
                device,
                DisplayTrustedDeviceName(device.Name),
                device.Side == PairedTrustedDeviceSide.AuthorizedDevice
                    ? "可帮助本机扫码登录"
                    : "本机保存了它的登录码",
                device.Side == PairedTrustedDeviceSide.AuthorizedDevice
                    ? "已授权"
                    : "可协助",
                new AsyncRelayCommand(() => RemovePairedDeviceAsync(device))));
        }

        OnPropertyChanged(nameof(HasPairedDevices));
        OnPropertyChanged(nameof(PairedDeviceCountText));
    }

    private async Task RemovePairedDeviceAsync(PairedTrustedDevice device)
    {
        if (IsRecoveryBusy) return;
        IsRecoveryBusy = true;
        TrustedDevicePairingError = null;
        try
        {
            await Access.RemovePairedTrustedDevice(
                new PairedTrustedDeviceId(device.Id, device.Side));
            await RefreshBioAsync(clearMessages: false);
            TrustedDevicePairingMessage = $"已移除 {DisplayTrustedDeviceName(device.Name)}";
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Remove paired trusted device failed");
            TrustedDevicePairingError = ex.Message;
        }
        finally
        {
            IsRecoveryBusy = false;
        }
    }

    private static string DisplayTrustedDeviceName(string? name)
    {
        var trimmed = name?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) || trimmed.Contains('\uFFFD')
            ? "另一台设备（名称编码异常，建议重新配对）"
            : trimmed;
    }

    [RelayCommand]
    private Task RefreshBio() => RefreshBioAsync();

    [RelayCommand]
    private void BeginSaveBio()
    {
        BioError = null;
        BioMessage = null;
        BioPassword = "";
        IsSavingBio = true;
    }

    [RelayCommand]
    private void CancelSaveBio()
    {
        IsSavingBio = false;
        BioPassword = "";
    }

    [RelayCommand]
    private async Task ConfirmSaveBioAsync()
    {
        if (IsBusy) return;
        if (string.IsNullOrEmpty(BioPassword))
        {
            BioError = "请输入当前主密码";
            return;
        }

        IsBusy = true;
        BioError = null;
        BioMessage = null;
        var password = BioPassword;
        try
        {
            await Access.ConfigurePasskey(new ConfigurePasskeyRequest
            {
                CurrentPassword = password,
                DeviceName = Environment.MachineName,
            });
            IsSavingBio = false;
            BioPassword = "";
            await RefreshBioAsync(clearMessages: false);
            BioMessage = "Passkey 已绑定当前设备，下次可用系统验证解锁";
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Save biometric credential failed");
            BioError = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task TestBioAsync()
    {
        if (BioBusy) return;
        BioBusy = true;
        BioError = null;
        BioMessage = null;
        try
        {
            if (await Bio.AuthenticateAsync("Tama", "验证系统验证是否可用（测试设置）"))
                BioMessage = "验证通过";
            else
                BioError = "验证未通过";
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Biometric test failed");
            BioError = ex.Message;
        }
        finally
        {
            BioBusy = false;
        }
    }

    [RelayCommand]
    private async Task ClearBioAsync()
    {
        Access.ClearPasskey();

        await RefreshBioAsync();
        BioMessage = "已清除 Passkey，之后可用主密码或应急包解锁";
    }

    // === 应急包与受信设备 ===

    [RelayCommand]
    private async Task StartRecoveryKitAsync()
    {
        SelectedTab = 1;
        if (IsRecoveryBusy) return;
        IsRecoveryBusy = true;
        RecoveryMessage = null;
        RecoveryError = null;
        try
        {
            _pendingRecoveryKit = await Access.CreateRecoveryKit();
            RecoveryShare1Saved = false;
            RecoveryShare2Saved = false;
            RecoveryShare3Saved = false;
            NotifyPendingRecoveryChanged();
            RecoveryMessage = "请分别保存三份份额，并放到三个不同的地方。全部保存后应急包才会生效。";
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Create recovery kit failed");
            RecoveryError = ex.Message;
        }
        finally
        {
            IsRecoveryBusy = false;
        }
    }

    [RelayCommand]
    private async Task SaveRecoveryShareAsync(string? indexText)
    {
        if (_pendingRecoveryKit is null || IsRecoveryBusy) return;
        if (!int.TryParse(indexText, out var zeroBased) || zeroBased is < 0 or > 2) return;

        IsRecoveryBusy = true;
        RecoveryError = null;
        try
        {
            var fileName = $"tama-recovery-{zeroBased + 1}-of-3.tama-share";
            var bytes = System.Text.Encoding.UTF8.GetBytes(_pendingRecoveryKit.Shares[zeroBased]);
            var location = await _dialogs.SaveFileAsync(
                fileName, bytes, extension: "tama-share",
                fileTypeName: "Tama 应急份额", mimeType: "text/plain");
            if (location is null)
            {
                RecoveryMessage = "已取消保存；三份全部保存前，新应急包不会生效。";
                return;
            }

            switch (zeroBased)
            {
                case 0: RecoveryShare1Saved = true; break;
                case 1: RecoveryShare2Saved = true; break;
                case 2: RecoveryShare3Saved = true; break;
            }

            if (!RecoverySharesAllSaved)
            {
                RecoveryMessage = "当前份额已保存。请继续保存其余份额。";
                return;
            }

            await Access.CommitRecoveryKit(new CommitRecoveryKitRequest
            {
                EnvelopeJson = _pendingRecoveryKit.EnvelopeJson,
            });
            _pendingRecoveryKit = null;
            NotifyPendingRecoveryChanged();
            await RefreshBioAsync(clearMessages: false);
            RecoveryMessage = "应急包已生效。旧的本机受信份额已失效；如需继续使用，请导入新应急包中的一份份额。";
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Save recovery share failed");
            RecoveryError = ex.Message;
        }
        finally
        {
            IsRecoveryBusy = false;
        }
    }

    [RelayCommand]
    private void CancelRecoveryKit()
    {
        _pendingRecoveryKit = null;
        RecoveryShare1Saved = false;
        RecoveryShare2Saved = false;
        RecoveryShare3Saved = false;
        NotifyPendingRecoveryChanged();
        RecoveryMessage = null;
        RecoveryError = null;
    }

    private void NotifyPendingRecoveryChanged()
    {
        OnPropertyChanged(nameof(HasPendingRecoveryKit));
        OnPropertyChanged(nameof(CanStartRecoveryKit));
        OnPropertyChanged(nameof(RecoveryActionText));
    }

    [RelayCommand]
    private void BeginSetRecoveryPassphrase()
    {
        SelectedTab = 1;
        RecoveryPassphrase = "";
        RecoveryPassphraseMessage = null;
        RecoveryPassphraseError = null;
        IsEditingRecoveryPassphrase = true;
    }

    [RelayCommand]
    private void CancelSetRecoveryPassphrase()
    {
        RecoveryPassphrase = "";
        RecoveryPassphraseError = null;
        IsEditingRecoveryPassphrase = false;
    }

    [RelayCommand]
    private async Task SaveRecoveryPassphraseAsync()
    {
        RecoveryPassphraseError = null;
        RecoveryPassphraseMessage = null;
        if (string.IsNullOrWhiteSpace(RecoveryPassphrase) || RecoveryPassphrase.Length < 12)
        {
            RecoveryPassphraseError = "恢复口令至少 12 个字符";
            return;
        }
        IsRecoveryBusy = true;
        try
        {
            await Access.SetRecoveryPassphrase(new SetRecoveryPassphraseRequest
            {
                Passphrase = RecoveryPassphrase,
            });
            IsEditingRecoveryPassphrase = false;
            RecoveryPassphrase = "";
            await RefreshBioAsync(clearMessages: false);
            RecoveryPassphraseMessage = "恢复口令已保存为密文。请记住口令本身，Tama 不会保存明文。";
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Set recovery passphrase failed");
            RecoveryPassphraseError = ex.Message;
        }
        finally
        {
            IsRecoveryBusy = false;
        }
    }

    [RelayCommand]
    private async Task ClearRecoveryPassphraseAsync()
    {
        RecoveryPassphraseError = null;
        RecoveryPassphraseMessage = null;
        try
        {
            Access.ClearRecoveryPassphrase();
            await RefreshBioAsync(clearMessages: false);
            RecoveryPassphraseMessage = "已移除恢复口令";
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Clear recovery passphrase failed");
            RecoveryPassphraseError = ex.Message;
        }
    }

    [RelayCommand]
    private async Task ScanTrustedDeviceQrAsync()
    {
        SelectedTab = 1;
        TrustedDevicePairingError = null;
        var scanned = await _dialogs.ScanQrCodeAsync(
            "识别可信设备二维码",
            "直接识别屏幕上的配对/登录二维码，或使用剪贴板截图、图片文件与摄像头。",
            raw =>
            {
                var ok = raw.StartsWith("tama://pair", StringComparison.OrdinalIgnoreCase)
                      || raw.StartsWith("tama://login", StringComparison.OrdinalIgnoreCase);
                return ok
                    ? (true, null)
                    : (false, "识别到了二维码，但不是 Tama 配对（tama://pair）或登录（tama://login）二维码");
            });

        if (string.IsNullOrWhiteSpace(scanned)) return;
        AppDeepLinkRouter.Receive(scanned);
    }

    [RelayCommand]
    private async Task BeginTrustedDevicePairingAsync()
    {
        SelectedTab = 1;
        if (IsRecoveryBusy) return;

        TrustedDevicePairingError = null;
        TrustedDevicePairingMessage = null;
        TrustedDeviceQr?.Dispose();
        TrustedDeviceQr = null;
        _pendingTrustedDeviceOfferId = "";
        TrustedDevicePairingCode = "";
        TrustedDeviceMutualCode = "";
        TrustedDeviceMutualCodeInput = "";
        IsEditingTrustedDevicePairing = true;
        IsRecoveryBusy = true;

        try
        {
            var offer = await Access.CreateTrustedDevicePairingOffer(
                new CreateTrustedDevicePairingOfferRequest
                {
                    DeviceName = Environment.MachineName,
                });
            _pendingTrustedDeviceOfferId = offer.OfferId;
            TrustedDeviceQr = QrCodeImageService.Create(offer.QrPayload);
            TrustedDevicePairingCode = offer.PairingCode;
            TrustedDeviceMutualCode = offer.MutualCode;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Create trusted-device pairing offer failed");
            TrustedDevicePairingError = ex.Message;
        }
        finally
        {
            IsRecoveryBusy = false;
        }
    }

    [RelayCommand]
    private async Task CommitTrustedDevicePairingAsync()
    {
        if (string.IsNullOrWhiteSpace(_pendingTrustedDeviceOfferId))
        {
            TrustedDevicePairingError = "请先生成二维码";
            return;
        }

        var enteredMutualCode = NormalizeMutualCode(TrustedDeviceMutualCodeInput);
        if (enteredMutualCode.Length != 6)
        {
            TrustedDevicePairingError = "请输入手机显示的 6 位互认码";
            return;
        }

        TrustedDevicePairingError = null;
        IsRecoveryBusy = true;
        try
        {
            await Access.CommitTrustedDevicePairing(new CommitTrustedDevicePairingRequest
            {
                OfferId = _pendingTrustedDeviceOfferId,
                MutualCode = enteredMutualCode,
            });
            _pendingTrustedDeviceOfferId = "";
            IsEditingTrustedDevicePairing = false;
            TrustedDeviceQr?.Dispose();
            TrustedDeviceQr = null;
            TrustedDevicePairingCode = "";
            TrustedDeviceMutualCode = "";
            TrustedDeviceMutualCodeInput = "";
            await RefreshBioAsync(clearMessages: false);
            TrustedDevicePairingMessage =
                "互认码验证通过，可信设备已添加。手机现在可以显示一次性离线恢复码。";
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Commit trusted-device pairing failed");
            TrustedDevicePairingError = ex.Message;
        }
        finally
        {
            IsRecoveryBusy = false;
        }
    }

    [RelayCommand]
    private void CancelTrustedDevicePairing()
    {
        if (!string.IsNullOrWhiteSpace(_pendingTrustedDeviceOfferId))
            Access.CancelTrustedDevicePairing(_pendingTrustedDeviceOfferId);
        _pendingTrustedDeviceOfferId = "";
        IsEditingTrustedDevicePairing = false;
        TrustedDeviceQr?.Dispose();
        TrustedDeviceQr = null;
        TrustedDevicePairingCode = "";
        TrustedDeviceMutualCode = "";
        TrustedDeviceMutualCodeInput = "";
        TrustedDevicePairingError = null;
    }

    private static string NormalizeMutualCode(string? value)
        => string.IsNullOrEmpty(value)
            ? ""
            : new string(value.Where(char.IsAsciiDigit).Take(6).ToArray());

    [RelayCommand]
    private async Task ImportDeviceShareAsync()
    {
        RecoveryError = null;
        RecoveryMessage = null;
        var picked = await _dialogs.PickFileNamedAsync("选择要保存到本机的恢复份额",
            "*.tama-share", "*.txt");
        if (picked is null) return;

        try
        {
            await Access.ImportDeviceShare(new ImportDeviceShareRequest
            {
                ShareText = System.Text.Encoding.UTF8.GetString(picked.Value.Bytes),
                DeviceName = Environment.MachineName,
            });
            await RefreshBioAsync(clearMessages: false);
            RecoveryMessage = "恢复份额已由当前设备的系统密钥保护";
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Import device share failed");
            RecoveryError = ex.Message;
        }
    }

    [RelayCommand]
    private async Task ExportDeviceShareAsync()
    {
        RecoveryError = null;
        RecoveryMessage = null;
        try
        {
            var share = await Access.ExportDeviceShare();
            if (string.IsNullOrWhiteSpace(share))
            {
                RecoveryError = "当前设备没有保存受信份额";
                return;
            }

            var location = await _dialogs.SaveFileAsync(
                "tama-device-share.tama-share",
                System.Text.Encoding.UTF8.GetBytes(share),
                extension: "tama-share",
                fileTypeName: "Tama 恢复份额",
                mimeType: "text/plain");
            RecoveryMessage = location is null ? "已取消导出" : "恢复份额已导出";
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Export device share failed");
            RecoveryError = ex.Message;
        }
    }

    [RelayCommand]
    private async Task ClearDeviceShareAsync()
    {
        Access.ClearDeviceShare();
        await RefreshBioAsync(clearMessages: false);
        RecoveryMessage = "已清除当前设备的恢复份额";
    }

    partial void OnThemeModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsSystemTheme));
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(IsLightTheme));
    }

    [RelayCommand]
    private void UseSystemTheme() => ApplyTheme(ThemeService.Mode.System);

    [RelayCommand]
    private void UseDarkTheme() => ApplyTheme(ThemeService.Mode.Dark);

    [RelayCommand]
    private void UseLightTheme() => ApplyTheme(ThemeService.Mode.Light);

    private void ApplyTheme(ThemeService.Mode mode)
    {
        _theme.Apply(mode);
        ThemeMode = mode.ToString().ToLowerInvariant();
    }

    // === 校时 ===

    private async Task LoadClockAsync()
    {
        try
        {
            var snapshot = Clock.LastSnapshot;
            if (snapshot is null)
            {
                ClockStatus = "尚未校时（点「重新检测」）";
                ClockSource = null;
                return;
            }
            Render(snapshot);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Read clock snapshot failed");
        }
    }

    [RelayCommand]
    private async Task RecheckClockAsync()
    {
        ClearError();
        IsBusy = true;
        try
        {
            var snapshot = await Clock.SyncAsync(force: true);
            Render(snapshot);
            _shell.Shell.Toast("已重新校时", ToastKind.Success);
        }
        catch (Exception ex)
        {
            Fail(ex, "校时失败：连不上任何时间源");
            await LoadClockAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Render(ClockSyncSnapshot snapshot)
    {
        var skewSeconds = (int)Math.Round(snapshot.Skew.TotalSeconds);
        ClockStatus = Math.Abs(skewSeconds) < 1
            ? "系统时间与网络时间一致"
            : $"本机比网络时间{(skewSeconds < 0 ? "慢" : "快")} {Math.Abs(skewSeconds)} 秒" +
              (snapshot.IsDrifted ? "（超过 30 秒，验证码已按网络时间校正）" : "");
        ClockSource = $"网络时间 {snapshot.NetworkUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} · 来源 {snapshot.Sources} 个 · 检测于 {snapshot.CheckedAt.ToLocalTime():HH:mm:ss}";
    }

    // === 导入 / 导出 ===
    //
    // 具体流程（选文件 → 要密码 → 确认分组 → 另存为）全在 VaultIoService 里：
    // 保险库页也有同样的入口，逻辑抄两份必然走样。这里只管忙碌态与错误落点。
    //
    // 「数据备份」是**导出 + 还原一体的卡片**：它们是同一个操作的正反两面，
    // 分到两处就会出现"导出在这儿、导入找不着"（这正是用户报的问题）。

    /// <summary>待导入的 JSON 字节（选完文件后暂存，点"开始导入"才真正落库）。</summary>
    private byte[]? _pendingBackup;

    [ObservableProperty] private UnifiedImportPreview? _importPreview;
    [ObservableProperty] private string? _restoreFileName;
    [ObservableProperty] private bool _importCiphers = true;
    [ObservableProperty] private bool _importPasskeys = true;
    [ObservableProperty] private bool _restoreFolders = true;
    [ObservableProperty] private bool _skipDuplicates = true;

    /// <summary>
    /// 还原正在进行。**不复用 <see cref="PageViewModel.IsBusy"/>**：这个页面里校时、存指纹也在用它，
    /// 文案会串成"正在还原…"出现在校时的时候。
    /// </summary>
    [ObservableProperty] private bool _isRestoring;

    /// <summary>导入结果（null = 还没跑过）。跑完就进**完成态**：预览收起、结果留在原地。</summary>
    [ObservableProperty] private string? _restoreSummary;
    [ObservableProperty] private string? _restoreDetail;

    /// <summary>这次到底有没有新条目或通行密钥进来。0 条时不能给"成功"语气。</summary>
    private bool _restoreAnyImported;

    public bool HasPreview => ImportPreview is not null;
    public bool HasRestoreResult => RestoreSummary is not null;
    public bool ShowRestoreSuccess => HasRestoreResult && _restoreAnyImported;
    public bool ShowRestoreNone => HasRestoreResult && !_restoreAnyImported;

    /// <summary>预览与结果互斥：导入完收起预览，只留完成态。</summary>
    public bool ShowPreview => HasPreview && !HasRestoreResult;

    /// <summary>只有认得出是受支持的 JSON 格式（Tama 备份或 Bitwarden 明文 JSON）时才展示复选框和开始按钮。</summary>
    public bool CanPreviewRestore => ImportPreview is { IsValid: true } && !HasRestoreResult;

    public bool HasPreviewCiphers => ImportPreview is { TotalCiphers: > 0 };
    public bool HasPreviewPasskeys => ImportPreview is { Passkeys: > 0 };

    public bool ShowInvalidPreview => ImportPreview is { IsValid: false };

    public bool CanRestore =>
        _pendingBackup is not null
        && ImportPreview is { IsValid: true } p
        && ((ImportCiphers && p.TotalCiphers > 0) || (ImportPasskeys && p.Passkeys > 0));

    public string PreviewTitle => ImportPreview switch
    {
        null => "",
        { IsValid: false } p => string.IsNullOrWhiteSpace(p.Error) ? "无法识别该 JSON 文件" : p.Error,
        var p => $"{RestoreFileName} · {p.FormatLabel} · 共 {p.TotalCiphers} 条" +
                 (p.Passkeys > 0 ? $" + 通行密钥 {p.Passkeys} 枚" : "") +
                 (p.ExportedAt is { } t ? $" · 导出于 {t.ToLocalTime():yyyy-MM-dd HH:mm}" : ""),
    };

    public string PreviewTypes => ImportPreview is { Types.Count: > 0 } p
        ? "包含：" + string.Join(" / ", p.Types.Select(t => $"{t.Type} {t.Count}"))
        : "";

    public string PreviewFolders => ImportPreview is { Folders.Count: > 0 } p
        ? $"文件夹：{string.Join("、", p.Folders.Take(6))}" + (p.Folders.Count > 6 ? $" 等 {p.Folders.Count} 个" : "")
        : "";

    partial void OnImportCiphersChanged(bool value) => OnPropertyChanged(nameof(CanRestore));
    partial void OnImportPasskeysChanged(bool value) => OnPropertyChanged(nameof(CanRestore));

    partial void OnImportPreviewChanged(UnifiedImportPreview? value)
    {
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(ShowPreview));
        OnPropertyChanged(nameof(CanPreviewRestore));
        OnPropertyChanged(nameof(HasPreviewCiphers));
        OnPropertyChanged(nameof(HasPreviewPasskeys));
        OnPropertyChanged(nameof(ShowInvalidPreview));
        OnPropertyChanged(nameof(CanRestore));
        OnPropertyChanged(nameof(PreviewTitle));
        OnPropertyChanged(nameof(PreviewTypes));
        OnPropertyChanged(nameof(PreviewFolders));
    }

    partial void OnRestoreSummaryChanged(string? value)
    {
        OnPropertyChanged(nameof(HasRestoreResult));
        OnPropertyChanged(nameof(ShowPreview));
        OnPropertyChanged(nameof(CanPreviewRestore));
        OnPropertyChanged(nameof(ShowRestoreSuccess));
        OnPropertyChanged(nameof(ShowRestoreNone));
    }

    [RelayCommand]
    private async Task PickBackupAsync()
    {
        ClearError();

        var picked = await _io.PickBackupAsync();
        if (picked is null) return;

        var (name, data, preview) = picked.Value;
        ApplyPickedBackup(name, data, preview);
    }

    /// <summary>
    /// "选完文件"之后的状态落地。**单独成方法**是为了让自动化（只 Debug，见 App.Automation.cs）
    /// 走同一条路径：系统文件选择器没法脚本化，但"选完之后的界面长什么样"必须能截图核对。
    /// </summary>
    internal void ApplyPickedBackup(string name, byte[] data, UnifiedImportPreview preview)
    {
        SelectedTab = 2;
        _restoreAnyImported = false;
        RestoreSummary = null;
        RestoreDetail = null;
        _pendingBackup = preview.IsValid ? data : null;
        RestoreFileName = name;
        ImportCiphers = preview.TotalCiphers > 0;
        ImportPasskeys = preview.Passkeys > 0;
        ImportPreview = preview;
        OnPropertyChanged(nameof(CanRestore));
    }

    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (_pendingBackup is null) return;

        ClearError();
        _restoreAnyImported = false;   // 先复位语气，再复位文字（顺序同 ApplyPickedBackup 的道理）
        RestoreSummary = null;         // 复位上一次的结果，免得把旧结果当成这次跑出来的
        RestoreDetail = null;
        IsRestoring = true;
        try
        {
            var outcome = await _io.RestoreAsync(_pendingBackup, new VaultImportOptions
            {
                ImportCiphers = ImportCiphers,
                ImportPasskeys = ImportPasskeys,
                RestoreFolders = RestoreFolders,
                SkipDuplicates = SkipDuplicates,
            });
            _restoreAnyImported = outcome.Imported > 0 || outcome.PasskeysImported > 0;
            RestoreSummary = outcome.Summary;
            RestoreDetail = outcome.Detail;
        }
        catch (Exception ex)
        {
            // 失败落在页面顶部的 Error 上（红字留在原地），不是一条几秒就消失的提示条
            Fail(ex, "导入失败");
        }
        finally
        {
            IsRestoring = false;
        }
    }

    /// <summary>收起预览 / 清掉完成态（"取消"与完成态里的"完成"共用）。</summary>
    [RelayCommand]
    private void ClearPreview()
    {
        _pendingBackup = null;
        ImportPreview = null;    // 通知里读 CanRestore 时 _pendingBackup 已经是 null，口径一致
        RestoreFileName = null;
        _restoreAnyImported = false;
        RestoreSummary = null;
        RestoreDetail = null;
    }

    [RelayCommand]
    private async Task ExportTamaAsync()
    {
        ClearError();
        IsBusy = true;
        try
        {
            await _io.ExportJsonAsync();
        }
        catch (Exception ex)
        {
            Fail(ex, "导出失败");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ExportBitwardenAsync()
    {
        ClearError();
        IsBusy = true;
        try
        {
            await _io.ExportBitwardenAsync();
        }
        catch (Exception ex)
        {
            Fail(ex, "导出失败");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ImportKdbxAsync()
    {
        ClearError();
        IsBusy = true;
        try
        {
            // 成功提示由 VaultIoService 发（成功语气 + 条数），这里不再重复写一行字
            await _io.ImportKdbxAsync();
        }
        catch (Exception ex)
        {
            Fail(ex, "导入失败");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Lock() => _shell.Shell.Lock();
}

public sealed record PairedDeviceRow(
    PairedTrustedDevice Device,
    string Name,
    string Detail,
    string Badge,
    IAsyncRelayCommand RemoveCommand)
{
    public string PairedAtText => $"配对于 {Device.PairedAt.ToLocalTime():yyyy-MM-dd HH:mm}";
}
