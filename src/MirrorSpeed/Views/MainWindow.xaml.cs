using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using MirrorSpeed.Models;
using MirrorSpeed.Services;
using MirrorSpeed.ViewModels;

namespace MirrorSpeed;

public sealed class HistoryChip
{
    public string Url { get; init; } = "";
    public string Label { get; init; } = "";
}

public partial class MainWindow : Window
{
    private enum ToastKind { Info, Success, Error }
    private enum StatusKind { Normal, Success, Error }

    private readonly SettingsService _settingsService = new();
    private readonly AppSettings _settings;
    private readonly GitHubApiService _api = new();
    private readonly ChannelProbeService _health = new();
    private readonly MirrorUpdateService _updater;
    private readonly DownloadManager _downloads;
    private readonly ObservableCollection<MirrorRowViewModel> _mirrorRows = new();

    private CancellationTokenSource? _analysisCts;
    private CancellationTokenSource? _healthCts;
    private CancellationTokenSource? _updateCts;

    private GitHubTarget? _current;
    private string? _errorRetryInput;
    private string? _errorOpenUrl;
    private List<ChannelViewModel> _singleChannels = new();
    private List<AssetViewModel> _releaseAssets = new();
    private List<AssetViewModel> _sourceAssets = new();
    private List<ChannelViewModel> _cloneChannels = new();
    private FrameworkElement? _openDrawer;
    private bool _loadingSettings;
    private bool _introPlayed;
    private bool _homeMode = true;

    public MainWindow()
    {
        InitializeComponent();

        _settings = _settingsService.Load();
        _updater = new MirrorUpdateService(_health);
        _downloads = new DownloadManager(() => _settings);
        _downloads.TaskEnqueued += OnDownloadEnqueued;
        _downloads.TaskFinished += OnDownloadFinished;
        _downloads.Tasks.CollectionChanged += (_, _) => UpdateDownloadsUi();

        DownloadsList.ItemsSource = _downloads.Tasks;
        MirrorList.ItemsSource = _mirrorRows;

        RefreshHistoryChips();
        LoadSettingsIntoUi();
        UpdateDownloadsUi();
        InitializeGitHubAccess();

        PreviewKeyDown += OnWindowPreviewKeyDown;
    }

    // ===================== 窗口生命周期 / 系统样式 =====================

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);

        try
        {
            // Windows 11 圆角（Win10 会忽略该属性）
            int pref = 2;
            DwmSetWindowAttribute(hwnd, 33, ref pref, sizeof(int));
        }
        catch
        {
            // ignore
        }
    }

    private const int WmGetMinMaxInfoMessage = 0x0024;
    private const uint MonitorDefaultToNearest = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfoMessage)
        {
            WmGetMinMaxInfo(hwnd, lParam);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void WmGetMinMaxInfo(IntPtr hwnd, IntPtr lParam)
    {
        try
        {
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    // MINMAXINFO 使用物理像素（本程序为 PerMonitorV2 DPI 感知）
                    mmi.ptMaxPosition.X = info.rcWork.Left - info.rcMonitor.Left;
                    mmi.ptMaxPosition.Y = info.rcWork.Top - info.rcMonitor.Top;
                    mmi.ptMaxSize.X = info.rcWork.Right - info.rcWork.Left;
                    mmi.ptMaxSize.Y = info.rcWork.Bottom - info.rcWork.Top;

                    double scale = GetDpiForWindow(hwnd) / 96.0;
                    if (scale <= 0) scale = 1;
                    mmi.ptMinTrackSize.X = (int)Math.Round(MinWidth * scale);
                    mmi.ptMinTrackSize.Y = (int)Math.Round(MinHeight * scale);
                    Marshal.StructureToPtr(mmi, lParam, true);
                }
            }
        }
        catch
        {
            // ignore
        }
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (!_introPlayed)
        {
            _introPlayed = true;
            if (HomeMark.Visibility == Visibility.Visible) AnimateIn(HomeMark, 0, 10, 300);
            AnimateIn(SearchPanelWrap, 55, 10, 280);
        }
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try { SearchBox.Focus(); } catch { }
        }), DispatcherPriority.ApplicationIdle);
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        // 开启（或正在切换）GitHub 访问加速时，关闭主窗口只隐藏到托盘，保持后台运行。
        if ((_accessActive || _accessBusy || _settings.AutoCopyVisitedRepoLink) && !_allowExit)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        CancelAnalysis();
        CancelAllHealth();
        try { _updateCts?.Cancel(); } catch { }

        // 关闭时中止未完成任务并清理临时文件/分片（避免残留 .part / .parts）
        foreach (var task in _downloads.Tasks.ToList())
        {
            if (task.Status == DownloadStatus.Completed) continue;
            _downloads.Cancel(task, discardArtifacts: true);
        }

        _settingsService.Save(_settings);
        CleanupAccessOnExit();
    }

    private void OnWindowStateChanged(object sender, EventArgs e)
    {
        MaximizeGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { /* ignore */ }
        }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeClick(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _openDrawer != null)
        {
            CloseDrawers();
            e.Handled = true;
        }
        else if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (_openDrawer == DownloadsDrawer) CloseDrawers(); else OpenDrawer(DownloadsDrawer);
            e.Handled = true;
        }
    }

    // ===================== 动画 / 通知 / 通用辅助 =====================

    private Brush Res(string key) => (Brush)FindResource(key);

    private static Brush SolidBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private static bool MotionEnabled => SystemParameters.ClientAreaAnimation;

    private static void AnimateIn(UIElement el, int delayMs, double offsetY = 14, int durationMs = 480)
    {
        TranslateTransform tt;
        if (el.RenderTransform is TranslateTransform existing && !existing.IsFrozen) tt = existing;
        else
        {
            tt = new TranslateTransform();
            el.RenderTransform = tt;
        }
        el.BeginAnimation(OpacityProperty, null);
        tt.BeginAnimation(TranslateTransform.YProperty, null);
        if (!MotionEnabled)
        {
            el.Opacity = 1;
            tt.Y = 0;
            return;
        }

        el.Opacity = 0;
        tt.Y = offsetY;

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Math.Max(140, durationMs - 140)))
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        el.BeginAnimation(OpacityProperty, fade);

        var slide = new DoubleAnimation(offsetY, 0, TimeSpan.FromMilliseconds(durationMs))
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut }
        };
        tt.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private static T? GetTag<T>(object sender) where T : class => (sender as FrameworkElement)?.Tag as T;

    private void ShowToast(string message, ToastKind kind = ToastKind.Info)
    {
        try
        {
            while (ToastHost.Children.Count >= 4) ToastHost.Children.RemoveAt(0);

            var (glyph, color) = kind switch
            {
                ToastKind.Success => ("\uE73E", Color.FromRgb(0x62, 0xD2, 0xB2)),
                ToastKind.Error => ("\uE783", Color.FromRgb(0xFF, 0x92, 0x88)),
                _ => ("\uE946", Color.FromRgb(0xFF, 0x80, 0x68))
            };
            var iconBrush = new SolidColorBrush(color);
            iconBrush.Freeze();

            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(13, 0, 0, 0) };
            panel.Children.Add(new TextBlock
            {
                Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12.5,
                Foreground = iconBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0)
            });
            panel.Children.Add(new TextBlock
            {
                Text = message, FontSize = 12.5, Foreground = Res("ToastTextBrush"),
                TextWrapping = TextWrapping.Wrap, MaxWidth = 360, VerticalAlignment = VerticalAlignment.Center
            });

            var stripe = new Border
            {
                Width = 4,
                Background = iconBrush,
                CornerRadius = new CornerRadius(3, 0, 0, 3),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            var content = new Grid();
            content.Children.Add(stripe);
            content.Children.Add(panel);
            var border = new Border
            {
                Background = Res("ToastBackgroundBrush"),
                BorderBrush = Res("ToastBorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(0, 9, 16, 9),
                Margin = new Thickness(0, 0, 0, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = content,
                RenderTransform = new TranslateTransform(0, -12),
                Opacity = 0
            };
            ToastHost.Children.Add(border);

            var tt = (TranslateTransform)border.RenderTransform;
            if (MotionEnabled)
            {
                var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
                border.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = easeOut });
                tt.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(-12, 0, TimeSpan.FromMilliseconds(320))
                    {
                        EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut }
                    });
            }
            else
            {
                border.Opacity = 1;
                tt.Y = 0;
            }

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(MotionEnabled ? 180 : 1)) { EasingFunction = easeIn };
                fade.Completed += (_, _) => ToastHost.Children.Remove(border);
                border.BeginAnimation(OpacityProperty, fade);
                if (MotionEnabled)
                    tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -10, TimeSpan.FromMilliseconds(200)) { EasingFunction = easeIn });
            };
            timer.Start();
        }
        catch
        {
            // ignore
        }
    }

    private async Task CopyTextAsync(string? text, string message = "已复制")
    {
        if (string.IsNullOrEmpty(text)) return;
        bool ok;
        try { ok = await ClipboardService.SetTextAsync(text); }
        catch { ok = false; }
        if (!ok)
        {
            ShowToast("剪贴板被占用", ToastKind.Error);
            return;
        }
        ShowToast(message, ToastKind.Success);
    }

    private void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ShowToast("链接无效", ToastKind.Error);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast("无法打开浏览器：" + ex.Message, ToastKind.Error);
        }
    }

    private void OpenFolder(string? fileToSelect = null)
    {
        var dir = DownloadManager.ResolveDownloadDir(_settings);
        try
        {
            Directory.CreateDirectory(dir);
            if (!string.IsNullOrEmpty(fileToSelect) && File.Exists(fileToSelect))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fileToSelect}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast("无法打开文件夹：" + ex.Message, ToastKind.Error);
        }
    }

    // ===================== 加载 / 错误提示 =====================

    private void ShowLoading(string title, string detail)
    {
        LoadingTitle.Text = title;
        LoadingDetail.Text = detail;
        LoadingCard.Visibility = Visibility.Visible;
        AnimateIn(LoadingCard, 0, 10, 360);
        if (MotionEnabled)
        {
            SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.15)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        else
        {
            SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            SpinnerRotate.Angle = 0;
        }
    }

    private void HideLoading()
    {
        SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        LoadingCard.Visibility = Visibility.Collapsed;
    }

    private void ShowError(string title, string detail, string? retryInput, string? openUrl, string? glyph = null)
    {
        ResultPanel.Visibility = Visibility.Collapsed;
        _errorRetryInput = retryInput;
        _errorOpenUrl = openUrl;
        ErrorTitle.Text = title;
        ErrorDetail.Text = detail;
        ErrorGlyph.Text = glyph ?? "\uE783";
        RetryButton.Visibility = string.IsNullOrEmpty(retryInput) ? Visibility.Collapsed : Visibility.Visible;
        OpenOriginalButton.Visibility = string.IsNullOrEmpty(openUrl) ? Visibility.Collapsed : Visibility.Visible;
        ErrorCard.Visibility = Visibility.Visible;
        AnimateIn(ErrorCard, 0, 12, 400);
        MainScroll.ScrollToTop();
    }

    private async void OnRetryClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_errorRetryInput)) await SubmitAsync(_errorRetryInput);
    }

    private void OnOpenErrorUrlClick(object sender, RoutedEventArgs e) => OpenUrl(_errorOpenUrl);

    // ===================== 历史记录 / 示例 =====================

    private void AddHistory(string url)
    {
        _settings.History.Remove(url);
        _settings.History.Insert(0, url);
        if (_settings.History.Count > 8)
            _settings.History.RemoveRange(8, _settings.History.Count - 8);
        _settingsService.Save(_settings);
        RefreshHistoryChips();
    }

    private void RefreshHistoryChips()
    {
        var chips = new List<HistoryChip>();
        foreach (var url in _settings.History)
        {
            var label = url;
            if (label.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) label = label[8..];
            else if (label.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) label = label[7..];
            if (label.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) label = label[4..];
            if (label.Length > 46) label = label[..45] + "…";
            chips.Add(new HistoryChip { Url = url, Label = label });
        }
        HistoryItems.ItemsSource = chips;

        bool has = chips.Count > 0;
        HistoryPanel.Visibility = _homeMode && has ? Visibility.Visible : Visibility.Collapsed;
        ExamplesRow.Visibility = _homeMode && !has ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>首页（居中展示图标与搜索框）与工作视图（顶部搜索框 + 结果）之间切换。</summary>
    private void SetHomeMode(bool home)
    {
        _homeMode = home;
        HomeMark.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        ContentPanel.VerticalAlignment = VerticalAlignment.Top;
        ContentPanel.Margin = home ? new Thickness(0, 48, 0, 44) : new Thickness(0, 20, 0, 44);
        SearchMetaText.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        SearchPanelWrap.Padding = home ? new Thickness(11, 10, 11, 10) : new Thickness(11, 7, 11, 7);
        SearchBox.Height = home ? 46 : 42;
        PasteButton.Width = home ? 42 : 38;
        PasteButton.Height = home ? 42 : 38;
        ParseButton.Padding = home ? new Thickness(19, 10, 19, 10) : new Thickness(19, 8, 19, 8);
        if (home)
        {
            ResultPanel.Visibility = Visibility.Collapsed;
            ErrorCard.Visibility = Visibility.Collapsed;
            LoadingCard.Visibility = Visibility.Collapsed;
            RefreshHistoryChips();
        }
        else
        {
            HistoryPanel.Visibility = Visibility.Collapsed;
            ExamplesRow.Visibility = Visibility.Collapsed;
        }
    }

    private void OnClearHistoryClick(object sender, RoutedEventArgs e)
    {
        _settings.History.Clear();
        _settingsService.Save(_settings);
        RefreshHistoryChips();
        ShowToast("已清空");
    }

    private async void OnHistoryChipClick(object sender, RoutedEventArgs e)
    {
        if (GetTag<HistoryChip>(sender) is not { } chip) return;
        SearchBox.Text = chip.Url;
        await SubmitAsync(chip.Url);
    }

    private async void OnExampleChipClick(object sender, RoutedEventArgs e)
    {
        if (GetTag<string>(sender) is not { Length: > 0 } url) return;
        SearchBox.Text = url;
        await SubmitAsync(url);
    }

    // ===================== 标题栏按钮 / 抽屉 =====================

    private void OnDownloadsButtonClick(object sender, RoutedEventArgs e)
    {
        if (_openDrawer == DownloadsDrawer) CloseDrawers();
        else OpenDrawer(DownloadsDrawer);
    }

    private void OnSettingsButtonClick(object sender, RoutedEventArgs e)
    {
        if (_openDrawer == SettingsDrawer)
        {
            CloseDrawers();
            return;
        }
        LoadSettingsIntoUi();
        OpenDrawer(SettingsDrawer);
    }

    private void OpenDrawer(FrameworkElement drawer)
    {
        if (_openDrawer == drawer && drawer.Visibility == Visibility.Visible) return;

        if (_openDrawer != null && _openDrawer != drawer)
        {
            _openDrawer.Visibility = Visibility.Collapsed;
            _openDrawer.RenderTransform = new TranslateTransform();
        }
        _openDrawer = drawer;

        if (drawer == DownloadsDrawer) UpdateDownloadsUi();

        DrawerScrim.Visibility = Visibility.Visible;
        drawer.Visibility = Visibility.Visible;
        double w = drawer.ActualWidth > 0 ? drawer.ActualWidth : drawer.Width > 0 ? drawer.Width : 486;

        if (!MotionEnabled)
        {
            DrawerScrim.BeginAnimation(OpacityProperty, null);
            DrawerScrim.Opacity = 1;
            drawer.BeginAnimation(OpacityProperty, null);
            drawer.Opacity = 1;
            drawer.RenderTransform = new TranslateTransform();
            return;
        }

        DrawerScrim.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });

        var tt = new TranslateTransform(w, 0);
        drawer.RenderTransform = tt;
        drawer.Opacity = 1;
        drawer.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0.78, 1, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        var slide = new DoubleAnimation(w, 0, TimeSpan.FromMilliseconds(420))
        {
            EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut }
        };
        tt.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private void CloseDrawers()
    {
        if (_openDrawer == null) return;
        var drawer = _openDrawer;
        _openDrawer = null;

        if (!MotionEnabled)
        {
            DrawerScrim.Visibility = Visibility.Collapsed;
            drawer.Visibility = Visibility.Collapsed;
            return;
        }

        var fade = new DoubleAnimation(DrawerScrim.Opacity, 0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fade.Completed += (_, _) => { if (_openDrawer == null) DrawerScrim.Visibility = Visibility.Collapsed; };
        DrawerScrim.BeginAnimation(OpacityProperty, fade);

        var tt = drawer.RenderTransform as TranslateTransform ?? new TranslateTransform();
        double w = drawer.ActualWidth > 0 ? drawer.ActualWidth : drawer.Width > 0 ? drawer.Width : 486;
        var slide = new DoubleAnimation(tt.X, w, TimeSpan.FromMilliseconds(250))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        slide.Completed += (_, _) => { if (_openDrawer == null) drawer.Visibility = Visibility.Collapsed; };
        tt.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private void OnScrimClick(object sender, MouseButtonEventArgs e) => CloseDrawers();

    private void OnCloseDrawerClick(object sender, RoutedEventArgs e) => CloseDrawers();
}
