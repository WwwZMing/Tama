using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using System.ComponentModel;
using Tama.Avalonia.Services;
using Tama.Avalonia.Views;
using Tama.Core.Contracts;
using Tama.Core.Interfaces;

namespace Tama.Avalonia.ViewModels;

/// <summary>
/// 应用壳：门禁状态机 + 页面导航 + 全局提示 + 时钟偏差横幅。
///
/// 与 Blazor 版的 <c>MainLayout</c> 对应，但简单得多——那边还要处理 "SSR 预渲染 / 电路首帧 /
/// Mud 抽屉 margin"，Avalonia 里只有一个窗口和一棵控件树，导航就是换一个 DataContext。
/// </summary>
public partial class ShellViewModel : ObservableObject, IShell
{
    private static readonly TimeSpan ClockPollInterval = TimeSpan.FromMinutes(5);

    private readonly AppSession _session;
    private readonly ThemeService _theme;
    private readonly AutoLockService _autoLock;
    private readonly ClipboardService _clipboard;
    private readonly Dictionary<AppPage, PageViewModel> _pages = new();

    private IVaultSyncNotifier? _notifier;
    private IVaultDataChangeNotifier? _dataChanges;
    private int _pendingDataRefresh;
    private IClockApi? _clock;
    private DispatcherTimer? _clockTimer;
    private CancellationTokenSource? _toastCts;

    public UnlockViewModel Unlock { get; }

    [ObservableProperty] private bool _isUnlocked;
    [ObservableProperty] private PageViewModel? _currentPage;
    [ObservableProperty] private AppPage _currentPageKey = AppPage.Vault;
    [ObservableProperty] private string? _toastMessage;
    [ObservableProperty] private ToastKind _toastKind;
    [ObservableProperty] private string? _clockWarning;

    /// <summary>当前浮层内容（对话框）。null = 没有浮层。</summary>
    [ObservableProperty] private Control? _overlayContent;

    private TaskCompletionSource? _overlayTcs;

    /// <summary>
    /// 窄屏（手机 / 窄窗口）：外层换成"顶栏 + 底部 Tab"，保险库切成"列表 ↔ 详情"两屏。
    ///
    /// 桌面由窗口宽度驱动（App.axaml.cs 里 &lt; 780 就置 true），Android 恒 true。
    /// </summary>
    [ObservableProperty] private bool _isCompact;

    /// <summary>
    /// 导航项：侧栏与底部 Tab **共用这一份数据**，只是控件模板不同。
    /// 原先侧栏是 6 个硬编码 Button，加移动端就得抄第二份——抄完必然走样。
    /// </summary>
    public IReadOnlyList<NavItem> NavItems { get; }

    /// <summary>侧栏的分组视图（底部 tab 不用它，tab 只认顺序）。</summary>
    public IReadOnlyList<NavGroup> NavGroups { get; }

    /// <summary>桌面壳（左侧栏）：已解锁且不是窄屏。</summary>
    public bool ShowDesktopShell => IsUnlocked && !IsCompact;

    /// <summary>移动壳（顶栏 + 底部 Tab）。</summary>
    public bool ShowMobileShell => IsUnlocked && IsCompact;

    /// <summary>
    /// 全窗环境光仅在桌面端或未解锁门禁页显示：手机端列表高频滚动时铺在最底层的全屏渐变
    /// 会增加每帧 Skia 像素合成开销，且在窄屏内容区几乎不可见。
    /// </summary>
    public bool ShowAmbientGlow => !IsCompact || !IsUnlocked;

    /// <summary>唯一 PageHost 的外边距：桌面让出左侧栏 234px，手机仅让出顶部安全区。</summary>
    public global::Avalonia.Thickness PageHostMargin => IsCompact
        ? new(0, SafeArea.Top, 0, 0)
        : new(234, 0, 0, 0);

    /// <summary>窄屏顶栏显示的当前页名（直接取导航项的完整标签，避免再抄一份标题表）。</summary>
    public string CurrentTitle => NavItems.FirstOrDefault(n => n.Page == CurrentPageKey)?.Label ?? "Tama";

    partial void OnCurrentPageKeyChanged(AppPage value)
    {
        SyncNavActive();
        OnPropertyChanged(nameof(CurrentTitle));
    }

    /// <summary>
    /// 把导航项的高亮跟当前页对齐。
    ///
    /// 不能只靠 <c>OnCurrentPageKeyChanged</c>：初始页是 Vault（默认值），
    /// 首次导航到 Vault 时 key **没有变化** → 变化回调不触发 → 6 个 tab 全是灰的
    /// （实测：保险库页截图里底部第一个 tab 没高亮，而设置页正常）。
    /// </summary>
    private void SyncNavActive()
    {
        foreach (var item in NavItems) item.IsActive = item.Page == CurrentPageKey;
    }

    partial void OnIsCompactChanged(bool value)
    {
        // 统一下发给所有已创建的页面（含以后新导航到的：见 NavigateAsync）
        foreach (var page in _pages.Values) page.IsCompact = value;

        OnPropertyChanged(nameof(ShowDesktopShell));
        OnPropertyChanged(nameof(ShowMobileShell));
        OnPropertyChanged(nameof(ShowAmbientGlow));
        OnPropertyChanged(nameof(PageHostMargin));
    }

    partial void OnIsUnlockedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowDesktopShell));
        OnPropertyChanged(nameof(ShowMobileShell));
        OnPropertyChanged(nameof(ShowAmbientGlow));
    }

    /// <summary>设置页会显示它：用户至少要能自己确认"跑的是哪个 GC"。</summary>
    public string GcLabel => GcDiagnostics.Describe();

    public bool IsDarkTheme => _theme.IsDark;

    /// <summary>侧栏底部那颗按钮的文案：显示"点一下会切到什么"，而不是当前状态。</summary>
    public string ThemeToggleLabel => _theme.IsDark ? "浅色模式" : "深色模式";
    public Geometry ThemeToggleIcon => _theme.IsDark ? Icons.Sun : Icons.Moon;

    /// <summary>深/浅直接互切（跟随系统仍然在设置页里选，这里不做三态循环）。</summary>
    [RelayCommand]
    private void ToggleTheme()
    {
        _theme.Apply(_theme.IsDark ? ThemeService.Mode.Light : ThemeService.Mode.Dark);
        OnPropertyChanged(nameof(ThemeToggleLabel));
        OnPropertyChanged(nameof(ThemeToggleIcon));
        OnPropertyChanged(nameof(IsDarkTheme));
    }

    /// <summary>
    /// 手机壳顶部内容让开系统栏的距离（DIP）。以前写死 24，现在取真实 insets：
    /// 不同机型状态栏高度不一样（24~32dp），写死就会出现"要么压住一点、要么空一截"。
    /// </summary>
    public global::Avalonia.Thickness ShellTopMargin => new(0, SafeArea.Top, 0, 0);

    /// <summary>手机底栏（浮动胶囊）的外边距：左右 14、底部 = 10 呼吸 + 手势条高度。</summary>
    public global::Avalonia.Thickness BottomBarMargin => new(14, 0, 14, 10 + SafeArea.Bottom);

    /// <summary>输入法弹出时，整个壳的底部让位给键盘；桌面平台恒为 0。</summary>
    public global::Avalonia.Thickness KeyboardMargin => new(0, 0, 0, KeyboardInset.Bottom);
    public bool IsMobileTabBarVisible => !KeyboardInset.IsVisible;

    public ShellViewModel(AppSession session, ThemeService theme, ShellAccessor shellAccessor, AutoLockService autoLock,
        ClipboardService clipboard)
    {
        _session = session;
        _theme = theme;
        _autoLock = autoLock;
        _clipboard = clipboard;
        shellAccessor.Value = this;
        _autoLock.AttachLockCallback(LockWithReason);

        NavItems = new[]
        {
            new NavItem(AppPage.Vault, "保险库", "保险库", Icons.Vault, page => _ = NavigateAsync(page)),
            new NavItem(AppPage.Generator, "生成器", "生成", Icons.Sparkle, page => _ = NavigateAsync(page)),
            new NavItem(AppPage.Watchtower, "安全卫士", "安全", Icons.Shield, page => _ = NavigateAsync(page)),
            new NavItem(AppPage.Accounts, "账号", "账号", Icons.User, page => _ = NavigateAsync(page)),
            new NavItem(AppPage.Passkeys, "通行密钥", "密钥", Icons.Key, page => _ = NavigateAsync(page)),
            new NavItem(AppPage.Settings, "设置", "设置", Icons.Gear, page => _ = NavigateAsync(page)),
        };

        // 侧栏按语义分三组（密码库 / 安全 / 账号）：六项平铺会把"我在干什么"这层信息丢掉。
        // 顺序与**底部 tab**（NavItems 的原始顺序）刻意不同：tab 要按使用频率排，
        // 侧栏按语义归类——两处各按各的逻辑，不强行统一。
        NavGroups = new[]
        {
            new NavGroup("密码库", new[] { NavItems[0], NavItems[4] }),
            new NavGroup("安全", new[] { NavItems[2], NavItems[1] }),
            new NavGroup("账号", new[] { NavItems[3], NavItems[5] }),
        };

        Unlock = new UnlockViewModel(session) { Unlocked = OnUnlockedAsync };
        Unlock.PropertyChanged += OnUnlockPropertyChanged;
        AppDeepLinkRouter.Register(HandleTrustedDeviceDeepLink);

        // 安全区变化（旋转 / 手势条显隐）→ 重新通知两个边距
        SafeArea.Changed += OnSafeAreaChanged;
        KeyboardInset.Changed += OnKeyboardInsetChanged;
    }

    private void OnSafeAreaChanged()
    {
        OnPropertyChanged(nameof(ShellTopMargin));
        OnPropertyChanged(nameof(PageHostMargin));
        OnPropertyChanged(nameof(BottomBarMargin));
    }

    private void OnKeyboardInsetChanged()
    {
        OnPropertyChanged(nameof(KeyboardMargin));
        OnPropertyChanged(nameof(IsMobileTabBarVisible));
    }

    /// <summary>
    /// 系统相机扫码返回时：
    ///   · 仍锁着 → 直接打开门禁页里的导入卡片；
    ///   · 已经解锁 → 在壳内显示同一套导入卡片。否则状态会被写进当前不可见的 UnlockView，
    ///     用户只觉得“扫了二维码，什么都没发生”。
    /// </summary>
    private void HandleTrustedDeviceDeepLink(string qrPayload)
        => _ = HandleTrustedDeviceDeepLinkAsync(qrPayload);

    private async Task HandleTrustedDeviceDeepLinkAsync(string qrPayload)
    {
        await Unlock.OpenDeepLinkAsync(qrPayload);
        if (!IsUnlocked) return;

        var view = new TrustedDeviceImportView { DataContext = Unlock };
        await ShowOverlayAsync(view, canDismiss: false);
    }

    private void OnUnlockPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UnlockViewModel.TrustedDeviceImportMutualCode)
            && !string.IsNullOrWhiteSpace(Unlock.TrustedDeviceImportMutualCode)
            && CurrentPage is SettingsViewModel settings)
        {
            _ = settings.RefreshTrustedDevicesAsync();
        }

        if (e.PropertyName == nameof(UnlockViewModel.IsTrustedDeviceImportOpen)
            && !Unlock.IsTrustedDeviceImportOpen
            && IsUnlocked
            && OverlayContent is TrustedDeviceImportView)
        {
            CloseOverlay();
        }

        if (e.PropertyName == nameof(UnlockViewModel.IsTrustedDeviceLoginRequestOpen)
            && !Unlock.IsTrustedDeviceLoginRequestOpen
            && IsUnlocked
            && OverlayContent is TrustedDeviceImportView)
        {
            CloseOverlay();
        }
    }

    // === 启动 ===

    public async Task InitializeAsync()
    {
        await Unlock.RefreshAsync();
        try
        {
            var status = await _session.Services.GetRequiredService<IAuthApi>().Status();
            if (status.IsUnlocked) await EnterShellAsync();
            else await TryAutoBiometricAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Shell initialization failed");
        }
    }

    private bool _bioAutoPromptTried;

    /// <summary>
    /// 启动时自动弹一次 Windows Hello / 指纹验证（旧版解锁页的行为）：既然已经保存过凭据，
    /// 就不该让人每次开应用都先敲一遍主密码。
    ///
    /// 三个"不弹"的条件都是有来历的：
    ///   · 已经试过一次 → 取消/失败后绝不再骚扰，手动按钮兜底（旧版 <c>_bioAutoTried</c>）；
    ///   · <see cref="UnlockViewModel.BioAvailable"/> 为假 → 平台不支持、没存凭据、或处在
    ///     72h 主密码重验证窗口内（这时按策略就不该允许 Hello 解锁）；
    ///   · 截图/自动化模式 → 验证窗会挡住渲染，而且自动化跑在隔离库上，弹了也没意义。
    /// </summary>
    public async Task TryAutoBiometricAsync()
    {
        if (_bioAutoPromptTried || IsUnlocked || !Unlock.BioAvailable) return;
        if (!UiPrefs.AutoBioPrompt) return;
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TAMA_UI_SNAPSHOT"))) return;

        _bioAutoPromptTried = true;
        try
        {
            await Unlock.RunBiometricAsync(showFailure: false);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Auto biometric unlock failed");
        }
    }

    private async Task OnUnlockedAsync()
    {
        await EnterShellAsync();
        await RefreshClockAsync(force: true);
    }

    /// <summary>
    /// **只给截图/自动化用**：直接用主密码解锁（没设过密码就先 Setup）。
    ///
    /// 调用点唯一，并且额外要求 <c>TAMA_DATA_DIR</c> 已重定向——所以这条路径不可能
    /// 碰到用户的真实数据目录。密码来自环境变量，不写盘、不记日志。
    /// </summary>
    internal async Task<bool> TryUnlockForAutomationAsync(string password)
    {
        if (!Tama.Core.AppPaths.IsDataDirOverridden)
        {
            Serilog.Log.Error("Automation unlock refused: TAMA_DATA_DIR is not set");
            return false;
        }

        try
        {
            var auth = _session.Services.GetRequiredService<IAuthApi>();
            var status = await auth.Status();
            if (status.IsUnlocked)
            {
                // 应急恢复会先把数据库密钥装进会话，再切换壳页面。此时再次走
                // UnlockAsync 会重复解锁并重新静默登记 Passkey，反而破坏恢复后的状态。
                await EnterShellAsync();
                return true;
            }

            if (!status.IsSetup) await auth.Setup(new SetupRequest { Password = password });
            else await auth.Unlock(new UnlockRequest { Password = password });

            await EnterShellAsync();
            return true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Automation unlock failed");
            return false;
        }
    }

    private async Task EnterShellAsync()
    {
        IsUnlocked = true;

        DetachSubscriptions();
        _pages.Clear();

        _notifier = _session.Services.GetRequiredService<IVaultSyncNotifier>();
        _notifier.Completed += OnVaultSyncCompleted;

        _dataChanges = _session.Services.GetRequiredService<IVaultDataChangeNotifier>();
        _dataChanges.Changed += OnVaultDataChanged;

        _clock = _session.Services.GetRequiredService<IClockApi>();
        _clock.Synced += OnClockSynced;

        await NavigateAsync(AppPage.Vault);
        StartClockTimer();
        _autoLock.OnUnlocked();
        _ = SyncNativePasskeysOnUnlockAsync();
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(ThemeToggleLabel));
        OnPropertyChanged(nameof(ThemeToggleIcon));
    }

    /// <summary>解锁后在后台把本机通行密钥元数据同步给 Windows 系统选择器（若已注册原生提供程序）。</summary>
    private async Task SyncNativePasskeysOnUnlockAsync()
    {
        try
        {
            var native = _session.Services.GetRequiredService<INativePasskeyProviderService>();
            if (!native.IsPlatformSupported) return;

            var status = native.GetStatus();
            if (status.State is not (NativePasskeyState.Enabled or NativePasskeyState.DisabledInSettings))
                return;

            var items = await _session.Services.GetRequiredService<IPasskeyApi>().ListLocalSyncItems();
            await native.SyncCredentialsAsync(items);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Background native passkey sync on unlock skipped");
        }
    }

    // === 导航 ===

    void IShell.Navigate(AppPage page) => _ = NavigateAsync(page);

    /// <summary>XAML 里的导航按钮统一走这一条（参数是枚举名，避免为六个页面写六个命令）。</summary>
    [RelayCommand]
    private Task GoAsync(string? page)
        => Enum.TryParse<AppPage>(page, out var target) ? NavigateAsync(target) : Task.CompletedTask;

    private async Task NavigateAsync(AppPage page)
    {
        if (!IsUnlocked && page != AppPage.Settings) return;

        try
        {
            if (!_pages.TryGetValue(page, out var vm))
            {
                vm = page switch
                {
                    AppPage.Vault => _session.Services.GetRequiredService<VaultViewModel>(),
                    AppPage.Generator => _session.Services.GetRequiredService<GeneratorViewModel>(),
                    AppPage.Watchtower => _session.Services.GetRequiredService<WatchtowerViewModel>(),
                    AppPage.Accounts => _session.Services.GetRequiredService<AccountsViewModel>(),
                    AppPage.Passkeys => _session.Services.GetRequiredService<PasskeysViewModel>(),
                    _ => _session.Services.GetRequiredService<SettingsViewModel>(),
                };
                _pages[page] = vm;
            }

            // 先让**上一个**页面收工（停 ticker 之类），再切
            if (CurrentPage is { } previous && !ReferenceEquals(previous, vm))
            {
                try { await previous.OnDeactivatedAsync(); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Page deactivate failed"); }
            }

            CurrentPage = vm;
            CurrentPageKey = page;
            SyncNavActive();   // 首次导航到默认页时 key 不变，补一次，否则 tab 不高亮
            vm.IsCompact = IsCompact;
            await vm.OnActivatedAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Navigation to {Page} failed", page);
            Toast($"打开页面失败：{ex.Message}");
        }
    }

    // === 锁定 ===

    [RelayCommand]
    private void Lock() => LockWithReason("已锁定");

    private void LockWithReason(string message)
    {
        if (!IsUnlocked) return;

        _autoLock.OnLocked();
        _clipboard.ClearIfOwned();
        DetachSubscriptions();
        StopClockTimer();
        CloseOverlay();

        _ = CurrentPage?.OnDeactivatedAsync();
        CurrentPage = null;
        _pages.Clear();
        ClockWarning = null;

        // 重建会话作用域 + 清掉内存里的数据库密钥与 SQLite 连接池
        _session.Reset();

        IsUnlocked = false;
        _ = Unlock.RefreshAsync();
        Toast(message);
    }

    void IShell.Lock() => Lock();

    // === 左右滑动切页（窄屏） ===

    /// <summary>
    /// 窄屏左右滑动切页。<paramref name="dir"/> = +1 下一项 / −1 上一项，按 <see cref="NavItems"/> 的顺序。
    ///
    /// 语义照搬 Blazor 版的 <c>shell.js</c> + <c>MainLayout.OnSwipeAsync</c>：
    ///   · 只在底栏页面之间来回，到两端不动作（不循环）；
    ///   · 当前页不在导航里就什么都不做（绝不猜用户的意图）。
    /// 额外一条手机上更符合直觉的：**保险库详情页右滑 = 返回列表**（不切到上一个 tab）。
    /// </summary>
    public void SwipeNavigate(int dir)
    {
        if (!IsUnlocked || !IsCompact || dir == 0) return;

        // 详情页右滑 → 退回列表（Android 上"右滑返回"是肌肉记忆，切页会让人懵）
        if (dir < 0 && CurrentPage is VaultViewModel { Selected: not null } vault)
        {
            vault.Selected = null;
            vault.SelectedRow = null;
            return;
        }

        var index = -1;
        for (var i = 0; i < NavItems.Count; i++)
        {
            if (NavItems[i].Page != CurrentPageKey) continue;
            index = i;
            break;
        }
        if (index < 0) return;

        var next = index + dir;
        if (next < 0 || next >= NavItems.Count) return;   // 两端到头，不动

        _ = NavigateAsync(NavItems[next].Page);
    }

    // === 浮层（对话框） ===

    /// <summary>点遮罩 / 按 Esc 是否允许关掉当前浮层（表单类浮层会设成 false）。</summary>
    public bool OverlayCanDismiss { get; private set; } = true;

    public async Task ShowOverlayAsync(Control content, bool canDismiss = true)
    {
        OverlayContent = content;
        OverlayCanDismiss = canDismiss;
        _overlayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await _overlayTcs.Task;
    }

    /// <summary>点遮罩 / Esc：允许关才关（关 = 走与"取消"相同的语义）。</summary>
    public void DismissOverlay()
    {
        if (OverlayContent is null || !OverlayCanDismiss) return;
        CloseOverlay();
    }

    public void CloseOverlay()
    {
        OverlayContent = null;
        var tcs = _overlayTcs;
        _overlayTcs = null;
        tcs?.TrySetResult();
    }

    // === 提示 ===

    void IShell.Toast(string message, ToastKind kind) => Toast(message, kind);

    /// <summary>
    /// 提示条的语气与图标。颜色在样式里（Border.toast / .ok / .err），
    /// 这里只把"是哪一类"和对应图标暴露给视图。
    /// </summary>
    public bool IsToastSuccess => ToastKind == ToastKind.Success;
    public bool IsToastError => ToastKind == ToastKind.Error;
    public Geometry ToastIcon => ToastKind switch
    {
        ToastKind.Success => Icons.Check,
        ToastKind.Error => Icons.Alert,
        _ => Icons.Info,
    };

    partial void OnToastKindChanged(ToastKind value)
    {
        OnPropertyChanged(nameof(IsToastSuccess));
        OnPropertyChanged(nameof(IsToastError));
        OnPropertyChanged(nameof(ToastIcon));
    }

    private void Toast(string message, ToastKind kind = ToastKind.Info)
    {
        ToastKind = kind;
        ToastMessage = message;

        _toastCts?.Cancel();
        var cts = new CancellationTokenSource();
        _toastCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(4), cts.Token);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ReferenceEquals(_toastCts, cts)) ToastMessage = null;
                });
            }
            catch (OperationCanceledException) { /* 被新的提示顶掉 */ }
        }, cts.Token);
    }

    // === 同步完成 ===

    private void OnVaultSyncCompleted(VaultSyncResult result)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (result.Busy) Toast("已有同步在进行中");
            else if (result.Total > 0) Toast($"已从云端同步：新增 {result.Imported} · 更新 {result.Updated} · 删除 {result.Removed}");

            if (CurrentPage is VaultViewModel vault) _ = vault.RefreshAsync();
            else if (CurrentPage is PasskeysViewModel passkeys) _ = passkeys.RefreshAsync();
        });
    }

    /// <summary>
    /// 本地数据库发生写入（含 Android Credential Manager、Windows 原生 Passkey、自动填充、浏览器扩展等）时，
    /// 通过位掩码合并短时间内的连续通知，在 UI 线程自动刷新当前活跃页面（平时零轮询、零耗电）。
    /// </summary>
    private void OnVaultDataChanged(VaultDataKind kind)
    {
        var previous = Interlocked.Or(ref _pendingDataRefresh, (int)kind);
        if (previous != 0) return;

        Dispatcher.UIThread.Post(() =>
        {
            var pending = (VaultDataKind)Interlocked.Exchange(ref _pendingDataRefresh, 0);
            if (!IsUnlocked || pending == 0) return;

            if ((pending & VaultDataKind.Passkeys) != 0 && CurrentPage is PasskeysViewModel passkeys)
                _ = passkeys.RefreshAsync();
            if ((pending & VaultDataKind.Ciphers) != 0 && CurrentPage is VaultViewModel vault)
                _ = vault.RefreshAsync();
        });
    }

    /// <summary>
    /// 应用切回前台时调用：
    ///   · 若后台系统入口（如 Android 通行密钥授权弹窗）已解锁会话，则主界面无缝进入已解锁状态；
    ///   · 若当前停留在通行密钥页，顺手刷新系统设置开关状态（刚从系统设置开启回来立即变绿）。
    /// </summary>
    public void OnAppResumed()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsUnlocked)
            {
                try
                {
                    if (_session.Services.GetRequiredService<IAuthSession>().IsUnlocked)
                        _ = OnUnlockedAsync();
                }
                catch { /* 宿主未就绪时忽略 */ }
                return;
            }

            if (CurrentPage is PasskeysViewModel passkeys)
                passkeys.RefreshNativeStatus();
        });
    }

    // === 时钟偏差 ===

    private void StartClockTimer()
    {
        StopClockTimer();
        _clockTimer = new DispatcherTimer { Interval = ClockPollInterval };
        _clockTimer.Tick += (_, _) => _ = RefreshClockAsync(force: false);
        _clockTimer.Start();
    }

    private void StopClockTimer()
    {
        _clockTimer?.Stop();
        _clockTimer = null;
    }

    private void OnClockSynced(ClockSyncSnapshot snapshot)
        => Dispatcher.UIThread.Post(() => UpdateClockWarning(snapshot));

    [RelayCommand]
    private async Task RecheckClockAsync()
    {
        var ok = await RefreshClockAsync(force: true);
        Toast(ok ? "已重新校时" : "校时失败：连不上任何时间源");
    }

    /// <summary>返回 false 表示这次校时失败（离线）。**失败不弹告警**——离线不是错误。</summary>
    private async Task<bool> RefreshClockAsync(bool force)
    {
        if (_clock is null) return false;
        try
        {
            var snapshot = await _clock.SyncAsync(force);
            UpdateClockWarning(snapshot);
            return true;
        }
        catch (Exception ex)
        {
            // 全部时间源都失败：沿用上次快照（可能为 null），界面上看起来就是"没有横幅"
            Serilog.Log.Debug(ex, "Clock sync failed");
            UpdateClockWarning(_clock.LastSnapshot);
            return false;
        }
    }

    private void UpdateClockWarning(ClockSyncSnapshot? snapshot)
    {
        if (snapshot is null || !snapshot.IsDrifted)
        {
            ClockWarning = null;
            return;
        }

        var minutes = (int)Math.Round(Math.Abs(snapshot.Skew.TotalMinutes));
        var direction = snapshot.Skew < TimeSpan.Zero ? "慢" : "快";
        var amount = minutes >= 1 ? $"{minutes} 分钟" : $"{Math.Abs((int)snapshot.Skew.TotalSeconds)} 秒";
        ClockWarning = $"系统时钟比网络时间{direction} {amount}，验证码已按网络时间校正";
    }

#if DEBUG
    /// <summary>仅截图自动化用：在保险库页选中某条（找不到就选第一条）。</summary>
    internal void OpenCipherForAutomation(string name)
    {
        if (!_pages.TryGetValue(AppPage.Vault, out var page) || page is not VaultViewModel vault) return;

        var row = vault.Rows.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))
                  ?? vault.Rows.FirstOrDefault();

        // 先清空再打开：窄屏由 ToggleRow 驱动就地展开，桌面由 SelectedRow 驱动右栏
        vault.CloseDetailCommand.Execute(null);
        if (row is not null) vault.ToggleRow(row);

        // TAMA_UI_SNAPSHOT_EDIT=1：顺带进编辑态（编辑表单的排版要单独核对）
        if (Environment.GetEnvironmentVariable("TAMA_UI_SNAPSHOT_EDIT") == "1" && vault.Selected is { } detail)
            detail.BeginEditCommand.Execute(null);
    }
#endif

    // === 订阅清理 ===
    private void DetachSubscriptions()
    {
        if (_notifier is not null) _notifier.Completed -= OnVaultSyncCompleted;
        _notifier = null;
        if (_dataChanges is not null) _dataChanges.Changed -= OnVaultDataChanged;
        _dataChanges = null;
        Interlocked.Exchange(ref _pendingDataRefresh, 0);

        if (_clock is not null) _clock.Synced -= OnClockSynced;
        _clock = null;
    }
}

/// <summary>
/// 一个导航项。<see cref="Label"/> 给桌面侧栏，<see cref="ShortLabel"/> 给手机底部 Tab
/// （"通行密钥"在 412dp 宽的 6 等分格子里放不下，缩成"密钥"）。
/// 命令挂在项自己身上，两套模板都不需要跨层强转 DataContext。
/// </summary>
public sealed partial class NavItem : ObservableObject
{
    private readonly Action<AppPage> _navigate;

    public NavItem(AppPage page, string label, string shortLabel, Geometry icon, Action<AppPage> navigate)
    {
        Page = page;
        Label = label;
        ShortLabel = shortLabel;
        Icon = icon;
        _navigate = navigate;
        GoCommand = new RelayCommand(() => _navigate(Page));
    }

    public AppPage Page { get; }
    public string Label { get; }
    public string ShortLabel { get; }
    public Geometry Icon { get; }
    public IRelayCommand GoCommand { get; }

    [ObservableProperty] private bool _isActive;
}

/// <summary>侧栏的一个分组（标题 + 若干导航项）。</summary>
public sealed class NavGroup
{
    public NavGroup(string title, IReadOnlyList<NavItem> items)
    {
        Title = title;
        Items = items;
    }

    public string Title { get; }
    public IReadOnlyList<NavItem> Items { get; }
}
