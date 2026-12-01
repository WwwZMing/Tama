using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Tama.Avalonia.ViewModels;
using Tama.Core.Contracts;
using ShapePath = global::Avalonia.Controls.Shapes.Path;

namespace Tama.Avalonia.Services;

/// <summary>
/// 轻量对话框：确认 / 单行输入 / 选文件 / 文件夹管理。
///
/// **所有对话框都走壳里的浮层，不用系统窗口**。理由：
///   · Android 是单视图宿主，没有可用的 owner <c>Window</c>，<c>ShowDialog</c> 根本弹不出来；
///   · 两条路径（桌面窗口 / 移动浮层）意味着两套布局、两种关闭语义，迟早走样。
/// 统一成浮层之后，桌面与安卓是同一份代码、同一套样式，也不需要把主窗口引用传进来。
/// </summary>
public sealed class DialogService(ShellAccessor shellAccessor)
{
    /// <summary>TopLevel（剪贴板与文件选择器要用）。由 App 在视图建好后接上。</summary>
    public Func<TopLevel?>? TopLevelProvider { get; set; }

    public async Task<bool> ConfirmAsync(string title, string message, string ok = "确定", string cancel = "取消")
    {
        var result = false;
        var okButton = new Button { Content = ok, Classes = { "primary" } };
        var cancelButton = new Button { Content = cancel, Classes = { "secondary" } };

        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(new TextBlock { Text = title, Classes = { "h2" } });
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 });
        body.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Children = { cancelButton, okButton },
        });

        var card = Card(body);
        var shell = shellAccessor.Shell;

        cancelButton.Click += (_, _) => shell.CloseOverlay();
        okButton.Click += (_, _) => { result = true; shell.CloseOverlay(); };

        await shell.ShowOverlayAsync(card);
        return result;
    }

    public async Task<string?> PromptAsync(string title, string label, string? initial = null)
    {
        string? result = null;
        var input = new TextBox { Text = initial ?? "", PlaceholderText = label, Classes = { "field" } };
        var okButton = new Button { Content = "确定", Classes = { "primary" } };
        var cancelButton = new Button { Content = "取消", Classes = { "secondary" } };

        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(new TextBlock { Text = title, Classes = { "h2" } });
        body.Children.Add(new TextBlock { Text = label, Classes = { "muted" } });
        body.Children.Add(input);
        body.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Children = { cancelButton, okButton },
        });

        var card = Card(body);
        var shell = shellAccessor.Shell;

        void Accept()
        {
            result = input.Text;
            shell.CloseOverlay();
        }

        cancelButton.Click += (_, _) => shell.CloseOverlay();
        okButton.Click += (_, _) => Accept();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Accept();
        };

        await shell.ShowOverlayAsync(card);
        return string.IsNullOrWhiteSpace(result) ? null : result.Trim();
    }

    /// <summary>选一个文件并把内容读成 byte[]（导入 .kdbx / .json 用）。取消返回 null。</summary>
    public async Task<byte[]?> PickFileAsync(string title, params string[] patterns)
        => (await PickFileNamedAsync(title, patterns))?.Bytes;

    /// <summary>
    /// 同 <see cref="PickFileAsync"/>，但连文件名一起返回——还原备份时要在界面上写出
    /// "正在还原 tama-export-20260322.json" 这种话，只拿到字节是没法说的。
    /// </summary>
    public async Task<(string Name, byte[] Bytes)?> PickFileNamedAsync(string title, params string[] patterns)
    {
        var storage = TopLevelProvider?.Invoke()?.StorageProvider;
        if (storage is null) return null;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            // MimeTypes 给 */* 是**必须**的：Android SAF 按 MIME 过滤，而 .kdbx 没有任何注册的
            // MIME 类型 —— 只给 Patterns 的话选择器会显示成空的，用户以为"选不了文件"（实测踩过）。
            FileTypeFilter = patterns.Length == 0
                ? null
                : [new FilePickerFileType(title) { Patterns = patterns, MimeTypes = ["*/*"] }],
        });

        if (files.Count == 0) return null;

        await using var stream = await files[0].OpenReadAsync();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return (files[0].Name, buffer.ToArray());
    }

    /// <summary>
    /// 系统"另存为"（Android 走 SAF、桌面走保存对话框），把字节写到用户选的位置。
    /// 返回用户看到的文件名/路径；取消返回 null。
    ///
    /// 导出功能在手机上唯一正确的落盘方式就是这个：直接写 Downloads 会落进应用沙盒，
    /// 文件管理器里根本看不到（表现为"导出没反应"）。
    /// </summary>
    public async Task<string?> SaveFileAsync(string suggestedName, byte[] bytes,
        string extension = "json", string fileTypeName = "JSON", string mimeType = "application/json")
    {
        var storage = TopLevelProvider?.Invoke()?.StorageProvider;
        if (storage is null) return null;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "保存导出文件",
            SuggestedFileName = suggestedName,
            // Avalonia Android 会无条件再拼一次 DefaultExtension；已经带扩展名时不重复。
            DefaultExtension = string.Equals(Path.GetExtension(suggestedName), "." + extension,
                StringComparison.OrdinalIgnoreCase) ? null : extension,
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType(fileTypeName)
                {
                    Patterns = [$"*.{extension}"],
                    MimeTypes = [mimeType],
                },
            ],
        });

        if (file is null) return null;

        await using var stream = await file.OpenWriteAsync();
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();

        return string.IsNullOrEmpty(file.Path.LocalPath) ? file.Name : file.Path.LocalPath;
    }

    /// <summary>
    /// 把任意视图放进壳内浮层（手机上的"新建条目"编辑器走这条）。
    /// 返回的 Task 在浮层被关闭时完成；关掉之后要做什么由调用方决定。
    /// </summary>
    public Task ShowOverlayAsync(Control content, bool canDismiss = true, bool wrapScroll = true)
        => shellAccessor.Shell.ShowOverlayAsync(Card(content, wrapScroll: wrapScroll), canDismiss);

    /// <summary>文件夹管理浮层（新建 / 就地改名 / 删除）。关掉后调用方自行刷新列表。</summary>
    public async Task ManageFoldersAsync(IFolderApi folders)
    {
        var vm = new FolderManagerViewModel(folders);
        var view = new Views.FolderManagerView { DataContext = vm };

        var shell = shellAccessor.Shell;
        vm.CloseRequested += shell.CloseOverlay;

        await vm.LoadAsync();
        await shell.ShowOverlayAsync(Card(view, padding: 20));
    }

    /// <summary>
    /// 桌面端离线二维码识别浮层（开源 ZXing.Net）：
    /// 支持一键识别当前屏幕、识别剪贴板截图/文本、从图片文件识别、以及系统摄像头实时扫码。
    /// 返回解码后的字符串；取消返回 null。
    /// </summary>
    public async Task<string?> ScanQrCodeAsync(
        string title,
        string subtitle,
        Func<string, (bool Ok, string? Error)>? validator = null)
    {
        string? accepted = null;
        CancellationTokenSource? cameraCts = null;
        WriteableBitmap? previewBitmap = null;
        var isBusy = false;

        var shell = shellAccessor.Shell;

        var statusText = new TextBlock
        {
            Classes = { "muted" },
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
        };

        var errorText = new TextBlock
        {
            Classes = { "error" },
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
        };

        var previewImage = new Image
        {
            Stretch = Stretch.UniformToFill,
        };

        var stopCameraBtn = new Button
        {
            Content = "停止摄像头",
            Classes = { "secondary" },
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(12, 5),
            MinHeight = 30,
            FontSize = 12,
        };

        var cameraContainer = new StackPanel
        {
            Spacing = 8,
            IsVisible = false,
            Children =
            {
                new Border
                {
                    CornerRadius = new CornerRadius(12),
                    ClipToBounds = true,
                    Height = 220,
                    Background = Brushes.Black,
                    Child = new Grid
                    {
                        Children =
                        {
                            previewImage,
                            new Border
                            {
                                Width = 156,
                                Height = 156,
                                CornerRadius = new CornerRadius(14),
                                BorderThickness = new Thickness(2),
                                BorderBrush = new SolidColorBrush(Color.Parse("#CC8184FF")),
                                HorizontalAlignment = HorizontalAlignment.Center,
                                VerticalAlignment = VerticalAlignment.Center,
                                IsHitTestVisible = false,
                            },
                        },
                    },
                },
                stopCameraBtn,
            },
        };

        void SetStatus(string? msg)
        {
            statusText.Text = msg ?? "";
            statusText.IsVisible = !string.IsNullOrEmpty(msg);
            if (!string.IsNullOrEmpty(msg))
            {
                errorText.IsVisible = false;
                errorText.Text = "";
            }
        }

        void SetError(string? msg)
        {
            errorText.Text = msg ?? "";
            errorText.IsVisible = !string.IsNullOrEmpty(msg);
            if (!string.IsNullOrEmpty(msg))
            {
                statusText.IsVisible = false;
                statusText.Text = "";
            }
        }

        void StopCamera()
        {
            var cts = Interlocked.Exchange(ref cameraCts, null);
            if (cts is not null)
            {
                try { cts.Cancel(); } catch { }
                cts.Dispose();
            }
            cameraContainer.IsVisible = false;
        }

        bool TryAccept(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var text = raw.Trim();
            if (validator is not null)
            {
                var (ok, err) = validator(text);
                if (!ok)
                {
                    SetError(err ?? "识别到的二维码格式不匹配");
                    return false;
                }
            }

            accepted = text;
            StopCamera();
            shell.CloseOverlay();
            return true;
        }

        var screenBtn = new Button
        {
            Classes = { "primary" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 40,
            IsVisible = PlatformHooks.CaptureScreenForQr is not null,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children =
                {
                    new ShapePath { Classes = { "icon" }, Data = Icons.QrCode, Width = 15, Height = 15 },
                    new TextBlock { Text = "直接识别当前屏幕", VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };

        var clipboardBtn = new Button
        {
            Classes = { "secondary" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = "剪贴板截图",
        };

        var fileBtn = new Button
        {
            Classes = { "secondary" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = "选择图片",
        };

        var cameraBtn = new Button
        {
            Classes = { "secondary" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsVisible = PlatformHooks.ScanCameraForQr is not null,
            Content = "摄像头扫码",
        };

        var closeBtn = new Button
        {
            Classes = { "iconbtn" },
            Content = new ShapePath { Classes = { "icon" }, Data = Icons.Close, Width = 15, Height = 15 },
        };
        ToolTip.SetTip(closeBtn, "关闭");

        void SetButtonsEnabled(bool enabled)
        {
            screenBtn.IsEnabled = enabled;
            clipboardBtn.IsEnabled = enabled;
            fileBtn.IsEnabled = enabled;
            cameraBtn.IsEnabled = enabled;
        }

        closeBtn.Click += (_, _) =>
        {
            StopCamera();
            shell.CloseOverlay();
        };

        stopCameraBtn.Click += (_, _) =>
        {
            StopCamera();
            SetStatus("已停止摄像头");
        };

        screenBtn.Click += async (_, _) =>
        {
            if (isBusy || PlatformHooks.CaptureScreenForQr is null) return;
            StopCamera();
            isBusy = true;
            SetButtonsEnabled(false);
            SetStatus("正在捕获当前屏幕并识别二维码…");

            var mainWindow = TopLevelProvider?.Invoke() as Window;
            var hidWindow = false;
            try
            {
                if (mainWindow is not null && mainWindow.IsVisible)
                {
                    mainWindow.Hide();
                    hidWindow = true;
                    await Task.Delay(220);
                }

                var frame = PlatformHooks.CaptureScreenForQr();

                if (hidWindow && mainWindow is not null)
                {
                    mainWindow.Show();
                    mainWindow.Activate();
                    hidWindow = false;
                }

                if (frame is null)
                {
                    SetError("无法捕获屏幕画面，请改用「剪贴板截图」或「选择图片」");
                    return;
                }

                var decoded = await Task.Run(() => QrCodeDecoder.DecodeWithTiling(frame.BgraPixels, frame.Width, frame.Height));
                if (string.IsNullOrEmpty(decoded))
                {
                    SetError("当前屏幕未检测到二维码。请确保二维码完整可见，或用 Win+Shift+S 截图后点「剪贴板截图」。");
                    return;
                }

                TryAccept(decoded);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Screen QR capture failed");
                SetError($"屏幕识别失败：{ex.Message}");
            }
            finally
            {
                if (hidWindow && mainWindow is not null)
                {
                    mainWindow.Show();
                    mainWindow.Activate();
                }
                isBusy = false;
                SetButtonsEnabled(true);
            }
        };

        clipboardBtn.Click += async (_, _) =>
        {
            if (isBusy) return;
            StopCamera();
            isBusy = true;
            SetButtonsEnabled(false);
            SetStatus("正在识别剪贴板内容…");
            try
            {
                var clipImg = PlatformHooks.ReadClipboardImageForQr?.Invoke();
                if (clipImg is not null)
                {
                    var decoded = await Task.Run(() => QrCodeDecoder.DecodeClipboardImage(clipImg));
                    if (!string.IsNullOrEmpty(decoded))
                    {
                        TryAccept(decoded);
                        return;
                    }
                    SetError("剪贴板图片里未检测到二维码，请重新框选清晰完整的二维码后重试。");
                    return;
                }

                // 剪贴板没有图片时，顺手兼容已复制好的 URI / 密钥文本
                var top = TopLevelProvider?.Invoke();
                if (top?.Clipboard is not null)
                {
                    var text = await top.Clipboard.TryGetTextAsync();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        if (TryAccept(text)) return;
                        return;
                    }
                }

                SetError("剪贴板为空。请先用 Win+Shift+S 截取二维码图片，再点此识别。");
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Clipboard QR decode failed");
                SetError($"剪贴板识别失败：{ex.Message}");
            }
            finally
            {
                isBusy = false;
                SetButtonsEnabled(true);
            }
        };

        fileBtn.Click += async (_, _) =>
        {
            if (isBusy) return;
            StopCamera();
            isBusy = true;
            SetButtonsEnabled(false);
            try
            {
                var picked = await PickFileNamedAsync("选择包含二维码的图片", "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp");
                if (picked is null) return;

                SetStatus($"正在识别 {picked.Value.Name}…");
                var decoded = await Task.Run(() => QrCodeDecoder.DecodeImageBytes(picked.Value.Bytes));
                if (string.IsNullOrEmpty(decoded))
                {
                    SetError($"在「{picked.Value.Name}」中未检测到二维码，请换一张更清晰的图片。");
                    return;
                }

                TryAccept(decoded);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "File QR decode failed");
                SetError($"图片识别失败：{ex.Message}");
            }
            finally
            {
                isBusy = false;
                SetButtonsEnabled(true);
            }
        };

        cameraBtn.Click += async (_, _) =>
        {
            if (isBusy || PlatformHooks.ScanCameraForQr is null) return;
            StopCamera();

            var cts = new CancellationTokenSource();
            cameraCts = cts;
            cameraContainer.IsVisible = true;
            SetStatus("正在打开摄像头，请将二维码对准取景框…");

            try
            {
                var decoded = await PlatformHooks.ScanCameraForQr(cts.Token, frame =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (cts.IsCancellationRequested) return;
                        if (previewBitmap is null ||
                            previewBitmap.PixelSize.Width != frame.Width ||
                            previewBitmap.PixelSize.Height != frame.Height)
                        {
                            previewBitmap?.Dispose();
                            previewBitmap = new WriteableBitmap(
                                new PixelSize(frame.Width, frame.Height),
                                new Vector(96, 96),
                                PixelFormat.Bgra8888,
                                AlphaFormat.Premul);
                            previewImage.Source = previewBitmap;
                        }

                        using (var fb = previewBitmap.Lock())
                        {
                            var rowBytes = frame.Width * 4;
                            if (fb.RowBytes == rowBytes)
                            {
                                Marshal.Copy(frame.BgraPixels, 0, fb.Address, frame.BgraPixels.Length);
                            }
                            else
                            {
                                for (var y = 0; y < frame.Height; y++)
                                    Marshal.Copy(frame.BgraPixels, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
                            }
                        }

                        previewImage.InvalidateVisual();
                    });
                });

                if (!string.IsNullOrEmpty(decoded))
                    TryAccept(decoded);
            }
            catch (OperationCanceledException)
            {
                // 用户取消
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Camera QR scan failed");
                StopCamera();
                SetError(ex.Message);
            }
        };

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 12,
            Children =
            {
                new Border
                {
                    Classes = { "itembadge", "accent" },
                    Child = new ShapePath { Classes = { "icon", "accent" }, Data = Icons.QrCode, Width = 18, Height = 18 },
                },
            },
        };
        var titleStack = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = title, Classes = { "h2" } },
                new TextBlock { Text = subtitle, Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap },
            },
        };
        Grid.SetColumn(titleStack, 1);
        Grid.SetColumn(closeBtn, 2);
        header.Children.Add(titleStack);
        header.Children.Add(closeBtn);

        var secondaryGrid = new Grid
        {
            ColumnDefinitions = PlatformHooks.ScanCameraForQr is not null
                ? new ColumnDefinitions("*,*,*")
                : new ColumnDefinitions("*,*"),
            ColumnSpacing = 8,
        };
        Grid.SetColumn(clipboardBtn, 0);
        Grid.SetColumn(fileBtn, 1);
        secondaryGrid.Children.Add(clipboardBtn);
        secondaryGrid.Children.Add(fileBtn);
        if (PlatformHooks.ScanCameraForQr is not null)
        {
            Grid.SetColumn(cameraBtn, 2);
            secondaryGrid.Children.Add(cameraBtn);
        }

        var body = new StackPanel
        {
            Spacing = 14,
            MinWidth = 380,
            Children =
            {
                header,
                cameraContainer,
                screenBtn,
                secondaryGrid,
                statusText,
                errorText,
            },
        };

        try
        {
            await shell.ShowOverlayAsync(Card(body, padding: 20));
        }
        finally
        {
            StopCamera();
            previewBitmap?.Dispose();
        }

        return accepted;
    }

    /// <summary>窄屏判定（由 App 接上 ShellViewModel.IsCompact）。</summary>
    public Func<bool>? IsCompactProvider { get; set; }

    /// <summary>
    /// 对话框外壳。
    ///
    /// 桌面 = 居中卡片（宽 560 上限）；手机 = **底部抽屉**：贴底、满宽、只圆上沿。
    /// 手机上居中卡片有两个毛病：一是键盘一弹就被顶到看不见，二是居中留白把正文挤成窄条。
    /// 贴底的抽屉更符合单手操作，也能跟"下滑收回"的直觉对上。
    /// </summary>
    private Control Card(Control content, double padding = 20, bool wrapScroll = true)
    {
        var compact = IsCompactProvider?.Invoke() == true;

        Control body = wrapScroll
            ? new ScrollViewer
            {
                Content = content,
                MaxHeight = compact ? 600 : 540,
            }
            : content;

        if (!wrapScroll)
            body.MaxHeight = compact ? 620 : 560;

        Control child = body;
        if (compact)
        {
            var container = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
            var handle = new Border { Classes = { "sheethandle" } };
            Grid.SetRow(handle, 0);
            Grid.SetRow(body, 1);
            container.Children.Add(handle);
            container.Children.Add(body);
            child = container;
        }

        return new Border
        {
            Classes = { "card", "dialog" },
            Padding = compact
                ? new Thickness(18, 10, 18, 18 + SafeArea.Bottom)
                : new Thickness(padding),
            BorderThickness = compact ? new Thickness(1, 1, 1, 0) : new Thickness(1),
            CornerRadius = compact ? new CornerRadius(24, 24, 0, 0) : new CornerRadius(20),
            MaxWidth = compact ? double.PositiveInfinity : 520,
            MinWidth = compact ? 0 : 360,
            HorizontalAlignment = compact ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
            Child = child,
        };
    }
}
