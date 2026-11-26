using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Tama.Avalonia.Services;
using Tama.Core.Contracts;

namespace Tama.Avalonia.ViewModels;

/// <summary>
/// 安全卫士（Watchtower）：弱密码 / 重复使用 / 撞库泄露 / 无 2FA / 不安全条目。
///
/// 报告本身带 12 小时缓存（服务端实现），所以进入页面直接请求、不做前端缓存；
/// 撞库检测要联网（HIBP k-anonymity），慢的时候界面必须看得出来"正在算"——
/// 那不是卡死，是这个页面本来就要等几秒。
/// </summary>
public partial class WatchtowerViewModel(AppSession session) : PageViewModel
{
    public ObservableCollection<SecurityIssueDto> Issues { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScoreText), nameof(ScoreProgress), nameof(IsScoreOk), nameof(IsScoreWarn), nameof(IsScoreDanger), nameof(ScoreCaption))]
    private double _score;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScoreText), nameof(ScoreProgress), nameof(IsScoreOk), nameof(IsScoreWarn), nameof(IsScoreDanger), nameof(ScoreCaption), nameof(TotalSummaryText), nameof(ShowNoIssues))]
    private bool _isLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalSummaryText))]
    private int _totalItems;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWeak), nameof(NoWeak))]
    private int _weak;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReused), nameof(NoReused))]
    private int _reused;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBreached), nameof(NoBreached))]
    private int _breached;

    [ObservableProperty] private int _no2Fa;
    [ObservableProperty] private int _unsecure;

    /// <summary>有问题才画问题列表；"没有发现问题"只在**分析过且确实为空**时出现。</summary>
    public bool HasIssues => Issues.Count > 0;
    public bool ShowNoIssues => IsLoaded && Issues.Count == 0;

    /// <summary>还没出结果时不要显示 0——"0 分 · 风险较高"会被误读成"库很危险"。</summary>
    public string ScoreText => IsLoaded ? $"{Math.Round(Score)}" : "—";
    public double ScoreProgress => IsLoaded ? Math.Clamp(Score / 100.0, 0, 1) : 0;
    public bool IsScoreOk => IsLoaded && Score >= 80;
    public bool IsScoreWarn => IsLoaded && Score >= 45 && Score < 80;
    public bool IsScoreDanger => IsLoaded && Score < 45;
    public bool HasBreached => Breached > 0;
    public bool HasWeak => Weak > 0;
    public bool HasReused => Reused > 0;
    public bool NoBreached => Breached == 0;
    public bool NoWeak => Weak == 0;
    public bool NoReused => Reused == 0;
    public string TotalSummaryText => IsLoaded ? $"共分析 {TotalItems} 个条目" : "正在检查弱密码、重复密码与撞库风险…";

    public string ScoreCaption => !IsLoaded ? "正在分析" : Score switch
    {
        >= 90 => "非常安全",
        >= 70 => "良好，有少量可优化项",
        >= 40 => "存在明显安全隐患",
        _ => "风险较高，建议尽快处理",
    };

    private IWatchtowerApi Watchtower => session.Services.GetRequiredService<IWatchtowerApi>();

    public override Task OnActivatedAsync() => RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        ClearError();
        try
        {
            var report = await Watchtower.Report();

            Score = report.Score;
            TotalItems = report.Stats.TotalItems;
            Weak = report.Stats.WeakPasswords;
            Reused = report.Stats.ReusedPasswords;
            Breached = report.Stats.BreachedPasswords;
            No2Fa = report.Stats.No2Fa;
            Unsecure = report.Stats.Unsecure;

            Issues.Clear();
            foreach (var issue in report.Issues) Issues.Add(issue);
            OnPropertyChanged(nameof(HasIssues));
            OnPropertyChanged(nameof(ShowNoIssues));

            IsLoaded = true;
        }
        catch (Exception ex)
        {
            Fail(ex, "安全报告生成失败（撞库检测需要联网）");
        }
        finally
        {
            IsBusy = false;
        }
    }
}
