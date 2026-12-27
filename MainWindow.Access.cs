using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using MirrorSpeed.Models;
using MirrorSpeed.Services;

namespace MirrorSpeed;

public partial class MainWindow
{
    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge", "chrome", "firefox", "quark", "brave", "opera", "vivaldi", "chromium",
        "thorium", "arc", "yandex", "zen", "librewolf", "waterfox"
    };

    private enum ProjectSource { BrowserTitle, BrowserAddress, Clipboard }

    private readonly GitHubAccessProbeService _accessProber = new();
    private readonly GitHubAccessElevationService _accessHosts = new();
    private TrayIconService? _trayIcon;
    private DispatcherTimer? _browserTimer;
    private CancellationTokenSource? _accessCts;

    private bool _accessActive;
    private bool _accessBusy;
    private string? _accessError;
    private string? _accessWarning;
    private string _accessBusyLabel = "正在解析 GitHub 域名…";
    private string _accessBusyBadge = "开启";
    private List<GitHubAccessMapping> _accessMappings = new();
    private DateTimeOffset? _accessAppliedAt;

    private string? _visitedProjectSlug;
    private string? _visitedProjectUrl;
    private ProjectSource _visitedProjectSource = ProjectSource.BrowserTitle;
    private string? _pendingProjectSlug;
    private string? _pendingProjectUrl;
    private int _pendingProjectHits;
    private bool _visitIsCurrent;
    private string? _lastAutoCopiedUrl;
    private string? _lastAutoFilledUrl;
    private DateTime _lastCopyAttemptUtc;
    private DateTime _lastVisitAt;
    private uint _lastClipboardSequence;
    private bool _addressReadInFlight;
    private DateTime _lastAddressRequestUtc;
    private IntPtr _lastAddressHwnd;
    private string? _lastAddressUrl;
    private bool _lastAddressReadOk;
    private DateTime _lastAddressReadUtc;

    private bool _allowExit;
    private bool _hideHintShown;

    // ===================== 初始化 / 托盘 =====================

    private void InitializeGitHubAccess()
    {
        _trayIcon = new TrayIconService(ShowFromBackground, OnTrayToggleRequested, OnTrayExitRequested);

        var active = _accessHosts.HasManagedBlock();
        var state = GitHubAccessStateStore.Load();
        if (active)
        {
            _accessActive = true;
            _accessMappings = state.Mappings;
            _accessAppliedAt = state.AppliedAt;
            if (_accessMappings.Count == 0)
            {
                try
                {
                    var hostsText = HostsFileService.ReadText(AccessPaths.HostsPath);
                    if (HostsBlockService.TryParseMappings(hostsText, out var parsed, out var updatedAt))
                    {
                        _accessMappings = parsed;
                        _accessAppliedAt ??= updatedAt;
                    }
                }
                catch
                {
                    // 读取失败仅影响展示，不改变 hosts 当前状态
                }
            }
        }
        else if (state.Active)
        {
            GitHubAccessStateStore.Save(new GitHubAccessState());
        }

        // 工程识别与自动复制不依赖 Hosts 加速开关，程序运行时始终开启。
        StartBrowserMonitoring(resetProject: true);
        TryConsumeCurrentClipboard();
        UpdateAccessUi();
    }

    public void ShowFromBackground()
    {
        try
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        }
        catch
        {
            // 忽略窗口恢复失败
        }
    }

    public void PrepareForSystemShutdown()
    {
        _allowExit = true;
        try { _accessCts?.Cancel(); } catch { }
        _browserTimer?.Stop();
    }

    private void OnTrayToggleRequested()
    {
        ShowFromBackground();
        _ = ToggleAccessAsync();
    }

    private async void OnTrayExitRequested()
    {
        await ExitFromTrayAsync();
    }

    private async void OnAccessButtonClick(object sender, RoutedEventArgs e)
    {
        await ToggleAccessAsync();
    }

    private async Task<bool> ToggleAccessAsync()
    {
        if (_accessBusy) return false;
        if (_accessActive) return await DisableAccessAsync();
        return await RunOptimizationAsync(reoptimize: false);
    }

    private async Task ExitFromTrayAsync()
    {
        if (_accessBusy)
        {
            ShowFromBackground();
            ShowToast("正在处理，请稍候再退出", ToastKind.Info);
            return;
        }

        ShowFromBackground();
        if (_accessActive && !await DisableAccessAsync())
        {
            ShowFromBackground();
            return;
        }

        _allowExit = true;
        Close();
    }

    private void HideToTray()
    {
        try { Hide(); } catch { }
        if (!_hideHintShown)
        {
            _hideHintShown = true;
            _trayIcon?.ShowBalloon("MirrorSpeed 仍在后台运行",
                "浏览 GitHub 仓库时会自动复制工程链接；右键托盘图标可退出。");
        }
    }

    private void CleanupAccessOnExit()
    {
        try { _accessCts?.Cancel(); } catch { }
        _browserTimer?.Stop();
        _trayIcon?.Dispose();
        _trayIcon = null;
    }

    // ===================== 优选 IP / 写入与恢复 hosts =====================

    private async void OnReoptimizeAccessClick(object sender, RoutedEventArgs e)
    {
        if (!_accessActive || _accessBusy) return;
        await RunOptimizationAsync(reoptimize: true);
    }

    private async Task<bool> RunOptimizationAsync(bool reoptimize)
    {
        if (_accessBusy) return false;
        _accessBusy = true;
        _accessError = null;
        _accessBusyLabel = "正在解析 GitHub 域名…";
        _accessBusyBadge = reoptimize ? "更新" : "开启";
        _accessCts?.Dispose();
        _accessCts = new CancellationTokenSource();
        var ct = _accessCts.Token;
        if (!reoptimize)
        {
            _accessMappings = new List<GitHubAccessMapping>();
            _accessAppliedAt = null;
            _accessWarning = null;
        }
        UpdateAccessUi();

        try
        {
            var progress = new Progress<string>(SetAccessProgress);
            var plan = await _accessProber.OptimizeAsync(progress, ct);

            if (plan.Mappings.Count == 0)
            {
                if (reoptimize)
                {
                    _accessWarning = "未找到可用的 GitHub IP，当前 Hosts 保持不变。";
                    ShowToast("未找到可用的 GitHub IP，当前加速保持不变", ToastKind.Error);
                }
                else
                {
                    _accessError = "未找到可用的 GitHub IP，请检查网络后重试。";
                    ShowToast(_accessError, ToastKind.Error);
                }
                return false;
            }

            if (reoptimize && SameMappings(plan.Mappings, _accessMappings))
            {
                _accessWarning = "当前 IP 已是最优，未修改 hosts。";
                ShowToast("当前 IP 已是最优，无需更新", ToastKind.Success);
                return true;
            }

            var warnings = new List<string>();
            if (plan.FailedDomains.Count > 0)
                warnings.Add("未找到可用 IP：" + string.Join("、", plan.FailedDomains));
            try
            {
                var currentHosts = HostsFileService.ReadText(AccessPaths.HostsPath);
                var conflicts = HostsBlockService.FindOtherEntries(currentHosts, GitHubAccessDomains.All);
                if (conflicts.Count > 0)
                    warnings.Add("hosts 中已有 GitHub 条目：" + string.Join("、", conflicts.Take(6)));
            }
            catch
            {
                // 冲突提示失败不影响写入
            }

            var appliedAt = DateTimeOffset.Now;
            var block = HostsBlockService.BuildBlock(plan.Mappings, appliedAt);
            SetAccessProgress("正在请求管理员权限写入 hosts…");
            var code = await _accessHosts.ApplyBlockAsync(block, ct);

            if (code == GitHubAccessElevationService.ElevationCancelledCode)
            {
                if (reoptimize)
                {
                    _accessWarning = "已取消管理员授权，当前 Hosts 保持不变。";
                    ShowToast("已取消授权，当前 Hosts 保持不变", ToastKind.Info);
                }
                else
                {
                    _accessError = "已取消管理员授权，未开启 GitHub 访问加速。";
                    ShowToast("已取消授权，未开启访问加速", ToastKind.Info);
                }
                return false;
            }
            if (code != 0)
            {
                var message = "写入 hosts 失败：" + DescribeHostError(code);
                if (reoptimize)
                {
                    _accessWarning = message;
                    ShowToast("更新 hosts 失败", ToastKind.Error);
                }
                else
                {
                    _accessError = message;
                    ShowToast("写入 hosts 失败", ToastKind.Error);
                }
                return false;
            }

            _accessActive = true;
            _accessMappings = plan.Mappings;
            _accessAppliedAt = appliedAt;
            _accessWarning = warnings.Count > 0 ? string.Join("\n", warnings) : null;
            GitHubAccessStateStore.Save(new GitHubAccessState
            {
                Active = true,
                AppliedAt = appliedAt,
                Mappings = plan.Mappings
            });

            if (reoptimize)
                ShowToast($"已更新优选 IP · {plan.Mappings.Count} 个域名", ToastKind.Success);
            else
                ShowToast($"已开启 GitHub 访问加速 · {plan.Mappings.Count} 个域名", ToastKind.Success);
            return true;
        }
        catch (OperationCanceledException)
        {
            if (reoptimize)
                ShowToast("已取消重新优选", ToastKind.Info);
            else
            {
                _accessError = "已取消 GitHub 访问加速。";
                ShowToast("已取消", ToastKind.Info);
            }
            return false;
        }
        catch (Exception ex)
        {
            if (reoptimize)
            {
                _accessWarning = "重新优选失败：" + ex.Message;
                ShowToast("重新优选失败：" + ex.Message, ToastKind.Error);
            }
            else
            {
                _accessError = "开启失败：" + ex.Message;
                ShowToast("开启失败：" + ex.Message, ToastKind.Error);
            }
            return false;
        }
        finally
        {
            _accessBusy = false;
            _accessCts?.Dispose();
            _accessCts = null;
            UpdateAccessUi();
        }
    }

    private async Task<bool> DisableAccessAsync()
    {
        if (_accessBusy) return false;
        if (!_accessActive) return true;

        _accessBusy = true;
        _accessError = null;
        _accessBusyLabel = "正在请求管理员权限恢复 hosts…";
        _accessBusyBadge = "关闭";
        _accessCts?.Dispose();
        _accessCts = new CancellationTokenSource();
        var ct = _accessCts.Token;
        UpdateAccessUi();

        try
        {
            var code = await _accessHosts.RemoveBlockAsync(ct);
            if (code == GitHubAccessElevationService.ElevationCancelledCode)
            {
                _accessError = "已取消管理员授权，GitHub 访问加速仍在运行。";
                ShowToast("已取消授权，加速仍在运行", ToastKind.Info);
                return false;
            }
            if (code != 0)
            {
                _accessError = "恢复 hosts 失败：" + DescribeHostError(code);
                ShowToast("恢复 hosts 失败", ToastKind.Error);
                return false;
            }

            _accessActive = false;
            _accessMappings = new List<GitHubAccessMapping>();
            _accessAppliedAt = null;
            _accessError = null;
            _accessWarning = null;
            GitHubAccessStateStore.Save(new GitHubAccessState());
            ShowToast("已关闭 GitHub 访问加速，hosts 已恢复", ToastKind.Success);
            return true;
        }
        catch (OperationCanceledException)
        {
            _accessError = "已取消恢复 hosts，GitHub 访问加速仍在运行。";
            return false;
        }
        catch (Exception ex)
        {
            _accessError = "恢复 hosts 失败：" + ex.Message;
            ShowToast("恢复 hosts 失败：" + ex.Message, ToastKind.Error);
            return false;
        }
        finally
        {
            _accessBusy = false;
            _accessCts?.Dispose();
            _accessCts = null;
            UpdateAccessUi();
        }
    }

    private void SetAccessProgress(string text)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => SetAccessProgress(text)));
            return;
        }
        _accessBusyLabel = text;
        if (_accessBusy)
        {
            AccessSummaryText.Text = text;
            AccessSummaryText.ToolTip = null;
        }
    }

    private static string DescribeHostError(int code) => code switch
    {
        2 => "提权参数无效",
        3 => "hosts 区块校验失败",
        4 => "无法读取或写入 hosts（可能被安全软件拦截）",
        GitHubAccessElevationService.VerifyFailedCode => "写入后复核失败",
        GitHubAccessElevationService.VerifyStillPresentCode => "恢复后仍检测到 MirrorSpeed 区块",
        _ => $"错误码 {code}"
    };

    private static bool SameMappings(
        IReadOnlyList<GitHubAccessMapping> left, IReadOnlyList<GitHubAccessMapping> right)
    {
        if (left.Count != right.Count) return false;
        var rightMap = right.ToDictionary(m => m.Domain, m => m.Ip, StringComparer.OrdinalIgnoreCase);
        return left.All(m => rightMap.TryGetValue(m.Domain, out var ip) &&
                             string.Equals(ip, m.Ip, StringComparison.OrdinalIgnoreCase));
    }

    // ===================== 界面状态 =====================

    private void UpdateAccessUi()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(UpdateAccessUi));
            return;
        }

        bool showCard = _accessActive || _accessBusy || !string.IsNullOrWhiteSpace(_accessError) ||
                        !string.IsNullOrEmpty(_visitedProjectSlug);
        AccessCard.Visibility = showCard ? Visibility.Visible : Visibility.Collapsed;
        AccessReoptimizeButton.Visibility = _accessActive && !_accessBusy
            ? Visibility.Visible : Visibility.Collapsed;
        AccessReoptimizeButton.IsEnabled = !_accessBusy;
        TitleAccessButton.IsEnabled = !_accessBusy;
        bool highlighted = _accessActive || _accessBusy;
        TitleAccessButton.Background = highlighted ? Res("AccentTintBrush") : Brushes.Transparent;
        TitleAccessButton.Foreground = highlighted ? Res("AccentBlueBrush") : SolidBrush("#4B4B50");
        TitleAccessGlyph.Text = _accessActive ? "\uE73E" : "\uE945";
        TitleAccessButton.ToolTip = _accessActive
            ? "点击关闭 GitHub 访问加速并恢复 hosts"
            : "Hosts 优选 IP，加速访问 GitHub";
        bool keepInBackground = _accessActive || _accessBusy || _settings.AutoCopyVisitedRepoLink;
        CloseButton.ToolTip = keepInBackground ? "最小化到托盘" : "关闭";

        if (_accessBusy)
        {
            AccessStateText.Text = "正在" + _accessBusyBadge + "…";
            AccessStateBadge.Background = Res("AccentTintBrush");
            AccessStateText.Foreground = Res("AccentBlueBrush");
            AccessSummaryText.Text = _accessBusyLabel;
            AccessSummaryText.Foreground = Res("TextMutedBrush");
            AccessSummaryText.ToolTip = null;
            AccessGlyphText.Foreground = Res("AccentBlueBrush");
        }
        else if (_accessActive)
        {
            AccessStateText.Text = "已加速";
            AccessStateBadge.Background = Res("AccentGreenTintBrush");
            AccessStateText.Foreground = SolidBrush("#248A3D");
            AccessSummaryText.Text = string.IsNullOrEmpty(_accessError)
                ? BuildAccessSummary() : _accessError;
            AccessSummaryText.Foreground = string.IsNullOrEmpty(_accessError)
                ? Res("TextMutedBrush") : Res("DangerBrush");
            AccessSummaryText.ToolTip = string.IsNullOrEmpty(_accessError) ? BuildAccessTooltip() : _accessError;
            AccessGlyphText.Foreground = Res("AccentBlueBrush");
        }
        else if (!string.IsNullOrEmpty(_accessError))
        {
            AccessStateText.Text = "未开启";
            AccessStateBadge.Background = Res("AccentRedTintBrush");
            AccessStateText.Foreground = Res("DangerBrush");
            AccessSummaryText.Text = _accessError;
            AccessSummaryText.Foreground = Res("DangerBrush");
            AccessSummaryText.ToolTip = _accessError;
            AccessGlyphText.Foreground = Res("TextMutedBrush");
        }
        else
        {
            AccessStateText.Text = "未开启";
            AccessStateBadge.Background = Res("AccentTintBrush");
            AccessStateText.Foreground = Res("AccentBlueBrush");
            AccessSummaryText.Text = "Hosts 优选 IP";
            AccessSummaryText.Foreground = Res("TextMutedBrush");
            AccessSummaryText.ToolTip = null;
        }

        UpdateVisitedUi();
    }

    private string BuildAccessSummary()
    {
        var text = _accessMappings.Count > 0
            ? $"Hosts 已生效 · {_accessMappings.Count} 个域名"
            : "Hosts 已生效";
        if (_accessAppliedAt != null)
            text += $" · 更新于 {_accessAppliedAt.Value.ToLocalTime():HH:mm}";
        return text;
    }

    private string? BuildAccessTooltip()
    {
        var lines = new List<string>();
        if (_accessAppliedAt != null)
            lines.Add($"更新时间：{_accessAppliedAt.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        foreach (var mapping in _accessMappings)
            lines.Add($"{mapping.Domain} → {mapping.Ip}（{mapping.LatencyMs} ms）");
        if (!string.IsNullOrEmpty(_accessWarning)) lines.Add(_accessWarning);
        return lines.Count > 0 ? string.Join("\n", lines) : null;
    }

    private void UpdateVisitedUi()
    {
        bool showCard = _accessActive || _accessBusy || !string.IsNullOrWhiteSpace(_accessError) ||
                        !string.IsNullOrEmpty(_visitedProjectSlug);
        AccessCard.Visibility = showCard ? Visibility.Visible : Visibility.Collapsed;

        if (string.IsNullOrEmpty(_visitedProjectSlug))
        {
            VisitedCaptionText.Text = "当前访问";
            VisitedProjectText.Text = "打开 GitHub 仓库页面后，这里会自动显示工程并复制链接";
            VisitedProjectText.ToolTip = null;
            VisitedCopyButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            VisitedCaptionText.Text = _visitIsCurrent
                ? "当前访问"
                : _visitedProjectSource == ProjectSource.Clipboard ? "剪贴板链接" : "最近访问";
            VisitedProjectText.Text = _visitedProjectSlug;
            var sourceText = _visitedProjectSource switch
            {
                ProjectSource.BrowserAddress => "浏览器地址栏",
                ProjectSource.BrowserTitle => "浏览器窗口标题",
                ProjectSource.Clipboard => "剪贴板",
                _ => ""
            };
            string copyState;
            if (!_settings.AutoCopyVisitedRepoLink) copyState = "自动复制已关闭";
            else if (_visitedProjectSource == ProjectSource.Clipboard) copyState = "链接来自剪贴板";
            else if (_lastAutoCopiedUrl == _visitedProjectUrl) copyState = "链接已自动复制到剪贴板";
            else copyState = "尚未复制，可点击右侧按钮复制";
            VisitedProjectText.ToolTip =
                $"{_visitedProjectUrl}\n识别时间：{_lastVisitAt:HH:mm:ss}\n来源：{sourceText}\n{copyState}";
            VisitedCopyButton.Visibility = Visibility.Visible;
        }
        _trayIcon?.Update(_accessActive, _accessBusy, _visitedProjectSlug, _visitIsCurrent);
    }

    // ===================== 当前访问工程的自动识别 =====================

    private void StartBrowserMonitoring(bool resetProject)
    {
        if (resetProject)
        {
            _visitedProjectSlug = null;
            _visitedProjectUrl = null;
            _visitedProjectSource = ProjectSource.BrowserTitle;
            _pendingProjectSlug = null;
            _pendingProjectUrl = null;
            _pendingProjectHits = 0;
            _visitIsCurrent = false;
            _lastAutoCopiedUrl = null;
            _lastAutoFilledUrl = null;
            _lastCopyAttemptUtc = DateTime.MinValue;
            _lastClipboardSequence = GetClipboardSequenceNumber();
            _addressReadInFlight = false;
            _lastAddressRequestUtc = DateTime.MinValue;
            _lastAddressHwnd = IntPtr.Zero;
            _lastAddressUrl = null;
            _lastAddressReadOk = false;
            _lastAddressReadUtc = DateTime.MinValue;
        }

        if (_browserTimer == null)
        {
            _browserTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(900)
            };
            _browserTimer.Tick += (_, _) => PollBrowserProject();
        }
        _browserTimer.Start();
    }

    private void StopBrowserMonitoring()
    {
        _browserTimer?.Stop();
        _pendingProjectSlug = null;
        _pendingProjectUrl = null;
        _pendingProjectHits = 0;
        _visitIsCurrent = false;
    }

    private void PollBrowserProject()
    {
        // 剪贴板序列号只在变化时读取；无论当前是否在浏览器中都要消费掉变化，避免陈旧内容以后误触发。
        bool clipboardChanged = false;
        string? clipboardText = null;
        var sequence = GetClipboardSequenceNumber();
        if (sequence != _lastClipboardSequence)
        {
            if (!_settings.AutoCopyVisitedRepoLink)
            {
                // 不启用自动处理时不读取剪贴板正文，只记录序列号避免以后追补旧内容。
                _lastClipboardSequence = sequence;
            }
            else if (TryGetClipboardText(out var text))
            {
                _lastClipboardSequence = sequence;
                clipboardChanged = text.Length > 0;
                clipboardText = text;
            }
        }

        bool browserForeground = TryGetForegroundBrowserWindow(out var hwnd, out var title);
        if (browserForeground)
        {
            StartAddressReadIfNeeded(hwnd);
            bool hasFreshAddress = _lastAddressHwnd == hwnd &&
                                   _lastAddressReadOk &&
                                   !string.IsNullOrEmpty(_lastAddressUrl) &&
                                   (DateTime.UtcNow - _lastAddressReadUtc).TotalSeconds < 3;
            if (hasFreshAddress)
            {
                var target = GitHubProjectUrlParser.TryParseProject(_lastAddressUrl);
                if (target != null)
                    ApplyBrowserProject(target, ProjectSource.BrowserAddress);
                else
                    MarkProjectNotCurrent();
            }
            else if (GitHubProjectTitleParser.TryParse(title) is { } project)
            {
                var slug = $"{project.Owner}/{project.Repo}";
                var url = GitHubProjectTitleParser.BuildRepositoryUrl(project.Owner, project.Repo);
                if (string.Equals(_pendingProjectSlug, slug, StringComparison.OrdinalIgnoreCase))
                {
                    _pendingProjectHits++;
                }
                else
                {
                    _pendingProjectSlug = slug;
                    _pendingProjectUrl = url;
                    _pendingProjectHits = 1;
                }

                if (_pendingProjectHits >= 2)
                {
                    ApplyBrowserProject(new GitHubTarget
                    {
                        Kind = TargetKind.Repo,
                        Owner = project.Owner,
                        Repo = project.Repo,
                        OriginalUrl = _pendingProjectUrl ?? url,
                        DisplayName = slug
                    }, ProjectSource.BrowserTitle);
                }
            }
            else
            {
                _pendingProjectSlug = null;
                _pendingProjectUrl = null;
                _pendingProjectHits = 0;
                MarkProjectNotCurrent();
            }
        }
        else
        {
            _pendingProjectSlug = null;
            _pendingProjectUrl = null;
            _pendingProjectHits = 0;
            MarkProjectNotCurrent();
        }

        // 剪贴板是第二来源：只处理新的剪贴板内容，且当前浏览器没有正在访问的 GitHub 工程时生效。
        if (clipboardChanged && _settings.AutoCopyVisitedRepoLink && !_visitIsCurrent &&
            !string.IsNullOrWhiteSpace(clipboardText))
        {
            var target = GitHubProjectUrlParser.TryParseProject(clipboardText);
            if (target != null) ApplyClipboardProject(target);
        }
    }

    private void MarkProjectNotCurrent()
    {
        if (!_visitIsCurrent) return;
        _visitIsCurrent = false;
        UpdateVisitedUi();
    }

    private void ApplyBrowserProject(GitHubTarget target, ProjectSource source)
    {
        var slug = $"{target.Owner}/{target.Repo}";
        var url = target.OriginalUrl;
        if (url.Length == 0) url = GitHubProjectTitleParser.BuildRepositoryUrl(target.Owner, target.Repo);

        bool changed = false;
        bool urlChanged = false;
        bool newProject = !string.Equals(_visitedProjectSlug, slug, StringComparison.OrdinalIgnoreCase);
        if (newProject)
        {
            _visitedProjectSlug = slug;
            _visitedProjectUrl = url;
            _visitedProjectSource = source;
            _lastVisitAt = DateTime.Now;
            _visitIsCurrent = true;
            changed = true;
            urlChanged = true;
        }
        else
        {
            if (!_visitIsCurrent)
            {
                _visitIsCurrent = true;
                changed = true;
            }

            if (!string.Equals(_visitedProjectUrl, url, StringComparison.OrdinalIgnoreCase))
            {
                // 地址栏不可用时会退回到标题，标题只能得到仓库根链接；不要把已得到的精确页面 URL 降级。
                bool downgrade = source == ProjectSource.BrowserTitle &&
                                 _visitedProjectSource == ProjectSource.BrowserAddress &&
                                 _visitedProjectUrl != null &&
                                 _visitedProjectUrl.StartsWith(url, StringComparison.OrdinalIgnoreCase) &&
                                 url.Length < _visitedProjectUrl.Length;
                if (!downgrade)
                {
                    _visitedProjectUrl = url;
                    _visitedProjectSource = source;
                    _lastVisitAt = DateTime.Now;
                    changed = true;
                    urlChanged = true;
                }
            }
            else if (source == ProjectSource.BrowserAddress &&
                     _visitedProjectSource != ProjectSource.BrowserAddress)
            {
                _visitedProjectSource = source;
                changed = true;
            }
        }

        if (_settings.AutoCopyVisitedRepoLink && urlChanged)
            AutoFillSearchBox(url);

        if (_settings.AutoCopyVisitedRepoLink && _visitedProjectUrl != null &&
            _lastAutoCopiedUrl != _visitedProjectUrl)
        {
            if (ClipboardContainsText(_visitedProjectUrl))
            {
                _lastAutoCopiedUrl = _visitedProjectUrl;
                changed = true;
            }
            else if ((DateTime.UtcNow - _lastCopyAttemptUtc).TotalSeconds >= 5)
            {
                _lastCopyAttemptUtc = DateTime.UtcNow;
                if (TrySetClipboardText(_visitedProjectUrl))
                {
                    _lastAutoCopiedUrl = _visitedProjectUrl;
                    MarkClipboardHandled();
                    changed = true;
                }
            }
        }

        if (changed) UpdateVisitedUi();
    }

    private void ApplyClipboardProject(GitHubTarget target)
    {
        var slug = $"{target.Owner}/{target.Repo}";
        var url = target.OriginalUrl;
        if (url.Length == 0) return;

        if (string.Equals(_visitedProjectSlug, slug, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(_visitedProjectUrl, url, StringComparison.OrdinalIgnoreCase) &&
            _visitedProjectSource == ProjectSource.Clipboard)
            return;

        _visitedProjectSlug = slug;
        _visitedProjectUrl = url;
        _visitedProjectSource = ProjectSource.Clipboard;
        _lastVisitAt = DateTime.Now;
        _visitIsCurrent = false;
        _pendingProjectSlug = null;
        _pendingProjectUrl = null;
        _pendingProjectHits = 0;

        if (_settings.AutoCopyVisitedRepoLink)
        {
            _lastAutoCopiedUrl = url;
            AutoFillSearchBox(url);
        }

        UpdateVisitedUi();
    }

    private void TryConsumeCurrentClipboard()
    {
        if (!_settings.AutoCopyVisitedRepoLink || _visitIsCurrent) return;
        if (!TryGetClipboardText(out var text)) return;
        if (GitHubProjectUrlParser.TryParseProject(text) is not { } target) return;
        ApplyClipboardProject(target);
    }

    private void AutoFillSearchBox(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        var current = (SearchBox.Text ?? "").Trim();
        if (current.Length > 0 &&
            !string.Equals(current, _lastAutoFilledUrl, StringComparison.OrdinalIgnoreCase))
            return;
        if (string.Equals(current, url, StringComparison.Ordinal))
        {
            _lastAutoFilledUrl = url;
            return;
        }
        SearchBox.Text = url;
        _lastAutoFilledUrl = url;
    }

    private void StartAddressReadIfNeeded(IntPtr hwnd)
    {
        if (_addressReadInFlight) return;
        if ((DateTime.UtcNow - _lastAddressRequestUtc).TotalMilliseconds < 1200) return;
        _lastAddressRequestUtc = DateTime.UtcNow;
        _addressReadInFlight = true;
        _ = Task.Run(() =>
        {
            string? url = null;
            try { url = BrowserUrlReader.TryGetAddress(hwnd); } catch { }
            try
            {
                Dispatcher.BeginInvoke(new Action(() => OnAddressReadCompleted(hwnd, url)));
            }
            catch
            {
                _addressReadInFlight = false;
            }
        });
    }

    private void OnAddressReadCompleted(IntPtr hwnd, string? url)
    {
        if (!Dispatcher.CheckAccess())
        {
            try { Dispatcher.BeginInvoke(new Action(() => OnAddressReadCompleted(hwnd, url))); } catch { }
            return;
        }
        _addressReadInFlight = false;
        if (_trayIcon == null) return;

        _lastAddressHwnd = hwnd;
        _lastAddressReadOk = !string.IsNullOrEmpty(url);
        _lastAddressUrl = url;
        _lastAddressReadUtc = DateTime.UtcNow;

        if (GetForegroundWindow() != hwnd) return;
        if (!_lastAddressReadOk || string.IsNullOrEmpty(url)) return;

        _pendingProjectSlug = null;
        _pendingProjectUrl = null;
        _pendingProjectHits = 0;
        var target = GitHubProjectUrlParser.TryParseProject(url);
        if (target != null) ApplyBrowserProject(target, ProjectSource.BrowserAddress);
        else MarkProjectNotCurrent();
    }

    private static bool TryGetForegroundBrowserWindow(out IntPtr hwnd, out string title)
    {
        hwnd = IntPtr.Zero;
        title = "";
        try
        {
            var foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) return false;
            GetWindowThreadProcessId(foreground, out var pid);
            if (pid == 0) return false;

            string processName;
            using (var process = Process.GetProcessById((int)pid))
                processName = process.ProcessName;
            if (!BrowserProcessNames.Contains(processName)) return false;

            hwnd = foreground;
            var buffer = new StringBuilder(1024);
            int length = GetWindowText(foreground, buffer, buffer.Capacity);
            if (length > 0) title = buffer.ToString();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetClipboardText(out string text)
    {
        text = "";
        for (int i = 0; i < 2; i++)
        {
            try
            {
                if (!Clipboard.ContainsText()) return true;
                text = Clipboard.GetText() ?? "";
                return true;
            }
            catch
            {
                Thread.Sleep(40);
            }
        }
        return false;
    }

    private void MarkClipboardHandled()
    {
        try { _lastClipboardSequence = GetClipboardSequenceNumber(); } catch { }
    }

    private static bool TrySetClipboardText(string text)
    {
        if (ClipboardContainsText(text)) return true;
        for (int i = 0; i < 3; i++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch
            {
                Thread.Sleep(40);
                // WPF/OLE 在个别环境下可能已写入数据但仍抛出异常，回读确认后再判定失败。
                if (ClipboardContainsText(text)) return true;
            }
        }
        try
        {
            Clipboard.SetDataObject(text, true);
            return true;
        }
        catch
        {
            Thread.Sleep(40);
            return ClipboardContainsText(text);
        }
    }

    private static bool ClipboardContainsText(string expected)
    {
        try
        {
            return Clipboard.ContainsText() && string.Equals(Clipboard.GetText(), expected, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private bool TryCopyVisitedProjectLink(bool silent = false)
    {
        if (string.IsNullOrEmpty(_visitedProjectUrl)) return false;
        if (TrySetClipboardText(_visitedProjectUrl))
        {
            _lastAutoCopiedUrl = _visitedProjectUrl;
            MarkClipboardHandled();
            if (!silent) ShowToast("已复制工程链接", ToastKind.Success);
            UpdateVisitedUi();
            return true;
        }
        if (!silent) ShowToast("剪贴板被占用，暂时无法复制", ToastKind.Error);
        return false;
    }

    private void OnCopyVisitedProjectClick(object sender, RoutedEventArgs e)
    {
        if (!TryCopyVisitedProjectLink()) return;
    }

    private void OnAutoCopyVisitedChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        bool on = AutoCopyVisitedToggle.IsChecked == true;
        if (_settings.AutoCopyVisitedRepoLink == on) return;
        _settings.AutoCopyVisitedRepoLink = on;
        SaveSettings();
        if (on)
        {
            _lastAutoCopiedUrl = null;
            if (!string.IsNullOrEmpty(_visitedProjectSlug))
                TryCopyVisitedProjectLink();
            else
                TryConsumeCurrentClipboard();
        }
        UpdateAccessUi();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}
