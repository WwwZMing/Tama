using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;

namespace Tama.Avalonia.Services;

/// <summary>
/// 剪贴板：复制密码后 **30 秒自动清空**，且在保险库锁定时立即清空；
/// Windows 上优先通过平台钩子附带「排除剪贴板历史（Win+V）与云同步」标记。
///
/// 只清"还是自己写进去的那一份"：用户中途复制了别的东西，不抹掉用户的新内容。
/// </summary>
public sealed class ClipboardService : IDisposable
{
    private static readonly TimeSpan ClearDelay = TimeSpan.FromSeconds(30);

    /// <summary>由 App 在窗口建好后塞进来（没有窗口就拿不到 TopLevel）。</summary>
    public Func<TopLevel?>? TopLevelProvider { get; set; }

    private CancellationTokenSource? _clearCts;
    private string? _lastCopiedText;

    public async Task CopyAsync(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;

        var topLevel = TopLevelProvider?.Invoke();
        var clipboard = topLevel?.Clipboard;

        var copiedByPlatform = false;
        try
        {
            copiedByPlatform = PlatformHooks.CopySensitiveToClipboard?.Invoke(text) == true;
        }
        catch
        {
            copiedByPlatform = false;
        }

        if (!copiedByPlatform)
        {
            if (clipboard is null) return;
            try
            {
                await clipboard.SetTextAsync(text);
            }
            catch
            {
                // 剪贴板被别的进程占着：不算致命错误，静默失败（界面别为此弹窗）
                return;
            }
        }

        Volatile.Write(ref _lastCopiedText, text);

        var nextCts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _clearCts, nextCts);
        if (previous is not null)
        {
            await previous.CancelAsync();
            previous.Dispose();
        }

        if (clipboard is not null)
            _ = ClearLaterAsync(clipboard, text, nextCts.Token);
    }

    /// <summary>保险库锁定时立即清掉自己写入的剪贴板内容（不必等满 30 秒）。</summary>
    public void ClearIfOwned() => _ = ClearNowAsync();

    public async Task ClearNowAsync()
    {
        var previous = Interlocked.Exchange(ref _clearCts, null);
        if (previous is not null)
        {
            try { await previous.CancelAsync(); } catch { /* ignore */ }
            previous.Dispose();
        }

        var owned = Interlocked.Exchange(ref _lastCopiedText, null);
        if (string.IsNullOrEmpty(owned)) return;

        var clipboard = TopLevelProvider?.Invoke()?.Clipboard;
        if (clipboard is null) return;

        await ClearIfMatchesOnUiAsync(clipboard, owned);
    }

    private async Task ClearLaterAsync(IClipboard clipboard, string copiedText, CancellationToken token)
    {
        try
        {
            await Task.Delay(ClearDelay, token);
            if (Interlocked.CompareExchange(ref _lastCopiedText, null, copiedText) == copiedText)
                await ClearIfMatchesOnUiAsync(clipboard, copiedText);
        }
        catch (OperationCanceledException)
        {
            // 又被复制了一次或已被锁定立即清空
        }
    }

    private static async Task ClearIfMatchesOnUiAsync(IClipboard clipboard, string expected)
    {
        try
        {
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                try
                {
                    // 只清自己写的那一份
                    if (await clipboard.TryGetTextAsync() == expected)
                        await clipboard.ClearAsync();
                }
                catch { /* 已经不可用就算了 */ }
            });
        }
        catch { /* 退出路径 UI 线程可能已停 */ }
    }

    public void Dispose()
    {
        var cts = Interlocked.Exchange(ref _clearCts, null);
        if (cts is null) return;
        cts.Cancel();
        cts.Dispose();
    }
}
