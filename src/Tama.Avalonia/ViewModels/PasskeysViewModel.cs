using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Tama.Avalonia.Services;
using Tama.Core.Contracts;
using Tama.Core.Interfaces;

namespace Tama.Avalonia.ViewModels;

/// <summary>通行密钥列表的一行（命令挂在行上，XAML 不用跨层强转 DataContext）。</summary>
public partial class PasskeyRow(PasskeyEntryDto dto, PasskeysViewModel owner) : ObservableObject
{
    public PasskeyEntryDto Dto { get; } = dto;
    public string CredentialId => Dto.CredentialId;
    public string RpId => Dto.RpId;
    public string? UserName => Dto.UserName;

    /// <summary>Bitwarden 同步下来的、只有公钥元数据、还不能用来登录。</summary>
    public bool IsCloudOnly => string.Equals(Dto.Source, "bitwarden", StringComparison.OrdinalIgnoreCase);

    public bool IsLocal => !IsCloudOnly;
    public string SourceText => IsCloudOnly ? "未启用（云端）" : "本机可用";
    public string Detail => string.IsNullOrWhiteSpace(UserName) ? $"计数器 {Dto.Counter}" : $"{UserName} · 计数器 {Dto.Counter}";

    [RelayCommand]
    private Task Adopt() => owner.AdoptAsync(this);

    [RelayCommand]
    private Task Delete() => owner.DeleteAsync(this);
}

/// <summary>
/// 通行密钥页。
///
/// 两条来源必须看得见区别：<c>Source == "bitwarden"</c> 的行 = **只有公钥元数据、还不能用**
/// （标签写"未启用（云端）"，给的是「启用」按钮而不是删除）；本机可用的那些才能删。
/// 创建入口不在这个页面——通行密钥由**网站**发起（navigator.credentials.create → 浏览器扩展）。
/// </summary>
public partial class PasskeysViewModel(AppSession session, ShellAccessor shell, DialogService dialogs) : PageViewModel
{
    public ObservableCollection<PasskeyRow> Entries { get; } = [];

    [ObservableProperty] private bool _isAvailable;
    [ObservableProperty] private bool _isEmpty;

    // 系统原生通行密钥提供程序状态（Windows 11 / Android 14+）
    [ObservableProperty] private bool _showNativeProvider;
    [ObservableProperty] private bool _supportsManualNativeRegistration = true;
    [ObservableProperty] private NativePasskeyState _nativeState;
    [ObservableProperty] private string _nativeSummary = "";
    [ObservableProperty] private string? _nativeDetail;
    [ObservableProperty] private bool _isNativeBusy;

    public bool IsNativeEnabled => NativeState == NativePasskeyState.Enabled;
    public bool IsNativeRegistered => NativeState is NativePasskeyState.Enabled or NativePasskeyState.DisabledInSettings;
    public bool CanRegisterNative => SupportsManualNativeRegistration && NativeState == NativePasskeyState.NotRegistered;
    public bool CanManageNativeRegistration => SupportsManualNativeRegistration && IsNativeRegistered;
    public bool CanOpenNativeSettings => NativeState is NativePasskeyState.DisabledInSettings or NativePasskeyState.Enabled;

    public string NativeBadgeText => NativeState switch
    {
        NativePasskeyState.Enabled => "已启用",
        NativePasskeyState.DisabledInSettings => "待在设置开启",
        NativePasskeyState.NotRegistered => "未注册",
        NativePasskeyState.NeedsPackaging => "需挂接包身份",
        _ => "不支持",
    };

    partial void OnNativeStateChanged(NativePasskeyState value)
    {
        OnPropertyChanged(nameof(IsNativeEnabled));
        OnPropertyChanged(nameof(IsNativeRegistered));
        OnPropertyChanged(nameof(CanRegisterNative));
        OnPropertyChanged(nameof(CanManageNativeRegistration));
        OnPropertyChanged(nameof(CanOpenNativeSettings));
        OnPropertyChanged(nameof(NativeBadgeText));
    }

    partial void OnSupportsManualNativeRegistrationChanged(bool value)
    {
        OnPropertyChanged(nameof(CanRegisterNative));
        OnPropertyChanged(nameof(CanManageNativeRegistration));
    }

    private IPasskeyApi Passkeys => session.Services.GetRequiredService<IPasskeyApi>();
    private INativePasskeyProviderService NativeProvider => session.Services.GetRequiredService<INativePasskeyProviderService>();

    private bool _refreshInFlight;
    private bool _refreshQueued;

    public override Task OnActivatedAsync() => RefreshAsync();

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_refreshInFlight)
        {
            _refreshQueued = true;
            return;
        }

        _refreshInFlight = true;
        try
        {
            do
            {
                _refreshQueued = false;
                ClearError();
                try
                {
                    IsAvailable = Passkeys.Available();
                    RefreshNativeStatus();
                    var entries = await Passkeys.List();
                    Entries.Clear();
                    foreach (var entry in entries) Entries.Add(new PasskeyRow(entry, this));
                    IsEmpty = Entries.Count == 0;
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            } while (_refreshQueued);
        }
        finally
        {
            _refreshInFlight = false;
        }
    }

    public void RefreshNativeStatus()
    {
        ShowNativeProvider = NativeProvider.IsPlatformSupported;
        SupportsManualNativeRegistration = NativeProvider.SupportsManualRegistration;
        if (!ShowNativeProvider) return;

        var status = NativeProvider.GetStatus();
        NativeState = status.State;
        NativeSummary = status.Summary;
        NativeDetail = status.Detail;
    }

    [RelayCommand]
    private async Task RegisterNativeProviderAsync()
    {
        if (IsNativeBusy) return;
        ClearError();
        IsNativeBusy = true;
        try
        {
            var items = await Passkeys.ListLocalSyncItems();
            var result = await NativeProvider.RegisterAsync(items);
            RefreshNativeStatus();
            if (result.Success) shell.Shell.Toast(result.Message, ToastKind.Success);
            else Error = result.Message;
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            IsNativeBusy = false;
        }
    }

    [RelayCommand]
    private async Task UnregisterNativeProviderAsync()
    {
        if (IsNativeBusy) return;
        var confirmed = await dialogs.ConfirmAsync("取消系统注册",
            "从 Windows 原生通行密钥提供程序列表中移除 Tama？不会删除保险库里的通行密钥。");
        if (!confirmed) return;

        ClearError();
        IsNativeBusy = true;
        try
        {
            var result = await NativeProvider.UnregisterAsync();
            RefreshNativeStatus();
            if (result.Success) shell.Shell.Toast(result.Message, ToastKind.Success);
            else Error = result.Message;
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            IsNativeBusy = false;
        }
    }

    [RelayCommand]
    private async Task SyncNativeCredentialsAsync()
    {
        if (IsNativeBusy) return;
        ClearError();
        IsNativeBusy = true;
        try
        {
            var items = await Passkeys.ListLocalSyncItems();
            var result = await NativeProvider.SyncCredentialsAsync(items);
            RefreshNativeStatus();
            if (result.Success) shell.Shell.Toast(result.Message, ToastKind.Success);
            else Error = result.Message;
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
        finally
        {
            IsNativeBusy = false;
        }
    }

    [RelayCommand]
    private void OpenNativeSettings() => NativeProvider.OpenSystemSettings();

    [RelayCommand]
    private async Task ImportJsonAsync()
    {
        var file = await dialogs.PickFileAsync("选择 Bitwarden 未加密导出（.json）", "*.json");
        if (file is null) return;

        try
        {
            var result = await Passkeys.ImportFromBitwardenJson(file);
            Report(result);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    [RelayCommand]
    private async Task AdoptAllAsync()
    {
        try
        {
            var result = await Passkeys.AdoptSyncedPasskeys();
            Report(result);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    public async Task AdoptAsync(PasskeyRow? row)
    {
        if (row is null) return;
        try
        {
            var result = await Passkeys.AdoptSyncedPasskeys(row.CredentialId);
            Report(result);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    public async Task DeleteAsync(PasskeyRow? row)
    {
        if (row is null) return;
        var confirmed = await dialogs.ConfirmAsync("删除通行密钥",
            $"删除「{row.RpId}」这一枚本机凭据？云端那一份不受影响。");
        if (!confirmed) return;

        try
        {
            await Passkeys.Delete(row.CredentialId);
            await RefreshAsync();
            shell.Shell.Toast("已删除", ToastKind.Success);
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    private void Report(PasskeyImportResult result)
    {
        var text = $"新增 {result.Imported} · 已存在 {result.Skipped} · 失败 {result.Failed}";
        if (result.Warnings.Count > 0) Error = string.Join("；", result.Warnings);
        shell.Shell.Toast(text);
    }
}
