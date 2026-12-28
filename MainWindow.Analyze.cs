using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MirrorSpeed.Models;
using MirrorSpeed.Services;
using MirrorSpeed.ViewModels;

namespace MirrorSpeed;

public partial class MainWindow
{
    // ===================== 搜索框事件 =====================

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await SubmitAsync(SearchBox.Text);
        }
    }

    private async void OnParseClick(object sender, RoutedEventArgs e) => await SubmitAsync(SearchBox.Text);

    private async void OnPasteClick(object sender, RoutedEventArgs e)
    {
        ClipboardReadResult read;
        try
        {
            read = await ClipboardService.ReadTextAsync();
        }
        catch
        {
            ShowToast("剪贴板被占用，请稍后再试", ToastKind.Info);
            return;
        }
        if (!read.Success)
        {
            ShowToast("剪贴板被占用，请稍后再试", ToastKind.Info);
            return;
        }
        var text = read.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            ShowToast("剪贴板为空", ToastKind.Info);
            return;
        }
        SearchBox.Text = text.Trim();
        await SubmitAsync(SearchBox.Text);
    }

    private async void OnCopyOriginalClick(object sender, RoutedEventArgs e)
    {
        if (_current != null) await CopyTextAsync(_current.OriginalUrl);
    }

    private void OnOpenOriginalClick(object sender, RoutedEventArgs e) => OpenUrl(_current?.OriginalUrl);

    // ===================== 解析主流程 =====================

    private async Task SubmitAsync(string? rawInput)
    {
        var input = (rawInput ?? "").Trim();
        if (input.Length == 0)
        {
            ShowToast("请粘贴链接", ToastKind.Info);
            SearchBox.Focus();
            return;
        }

        var target = GitHubLinkParser.Parse(input);
        if (target == null)
        {
            CancelAnalysis();
            CancelAllHealth();
            HideLoading();
            SetHomeMode(false);
            ShowError("无法识别链接",
                "粘贴 github.com 链接即可，例如 github.com/owner/repo 或 Release 附件地址。",
                null, null);
            return;
        }

        CancelAnalysis();
        CancelAllHealth();
        _analysisCts = new CancellationTokenSource();
        _healthCts = new CancellationTokenSource();
        var ct = _analysisCts.Token;

        _current = target;
        _errorRetryInput = null;
        _errorOpenUrl = null;
        ResetSections();

        AddHistory(target.OriginalUrl);
        SetHomeMode(false);
        ErrorCard.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Collapsed;
        ShowLoading("正在解析…", DescribeTarget(target));
        MainScroll.ScrollToTop();

        try
        {
            await AnalyzeAsync(target, ct);
        }
        catch (OperationCanceledException)
        {
            // 被新的解析请求取代
        }
        catch (GitHubApiException ex)
        {
            if (ct.IsCancellationRequested) return;
            HideLoading();
            ShowError(ErrorTitleFor(ex), ex.Message, target.OriginalUrl, target.OriginalUrl);
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            HideLoading();
            ShowError("解析失败", "出现意外错误：" + ex.Message, target.OriginalUrl, target.OriginalUrl, "\uE783");
        }
    }

    private void CancelAnalysis()
    {
        try { _analysisCts?.Cancel(); } catch { }
        _analysisCts = null;
    }

    private void CancelAllHealth()
    {
        try { _healthCts?.Cancel(); } catch { }
        _healthCts = null;
    }

    private void ResetSections()
    {
        _singleChannels = new List<ChannelViewModel>();
        _releaseAssets = new List<AssetViewModel>();
        _sourceAssets = new List<AssetViewModel>();
        _cloneChannels = new List<ChannelViewModel>();

        SingleSection.Visibility = Visibility.Collapsed;
        ReleaseSection.Visibility = Visibility.Collapsed;
        SourceSection.Visibility = Visibility.Collapsed;
        CloneSection.Visibility = Visibility.Collapsed;
        NoticeBar.Visibility = Visibility.Collapsed;

        SingleChannelsList.ItemsSource = null;
        ReleaseAssetsList.ItemsSource = null;
        SourceList.ItemsSource = null;
        CloneList.ItemsSource = null;

        SingleSectionTitle.Text = "下载通道";
        SingleSectionSub.Text = "";
        ReleaseSectionTitle.Text = "Release 附件";
        ReleaseSectionSub.Text = "";
        ReleaseTagBadge.Visibility = Visibility.Visible;
        ReleaseTagText.Text = "";
        SourceSectionSub.Text = "";
        CloneSectionSub.Text = "";
        HeaderExtraBadge.Visibility = Visibility.Collapsed;
        HeaderExtraText.Text = "";
    }

    private void ShowNotice(string text)
    {
        NoticeText.Text = text;
        NoticeBar.Visibility = Visibility.Visible;
    }

    private static string ErrorTitleFor(GitHubApiException ex) => ex.Kind switch
    {
        GitHubApiErrorKind.NotFound => "未找到资源",
        GitHubApiErrorKind.RateLimited => "API 暂时受限",
        GitHubApiErrorKind.Network => "无法连接 GitHub",
        _ => "解析失败"
    };

    private static string ShortId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        return id.Length > 8 ? id[..8] + "…" : id;
    }

    private static string DescribeTarget(GitHubTarget t) => t.Kind switch
    {
        TargetKind.ReleaseAsset => $"{t.Owner}/{t.Repo}",
        TargetKind.Repo => $"{t.Owner}/{t.Repo}",
        TargetKind.ReleasePage => $"{t.Owner}/{t.Repo}" + (string.IsNullOrEmpty(t.Tag) ? "" : $" · {t.Tag}"),
        TargetKind.Archive => $"{t.Owner}/{t.Repo}",
        TargetKind.Raw => $"{t.Owner}/{t.Repo} · {t.Ref}",
        TargetKind.Blob => $"{t.Owner}/{t.Repo} · {t.Ref}",
        TargetKind.Tree => $"{t.Owner}/{t.Repo} · {t.Ref}",
        TargetKind.Gist => $"Gist {ShortId(t.GistId)}",
        TargetKind.GistFile => t.DisplayName ?? "",
        _ => t.DisplayName ?? ""
    };

    private void SetHeader(string glyph, string typeLabel, string title, string subtitle,
        string color, string? extra = null)
    {
        HeaderGlyphText.Text = glyph;
        HeaderIconTile.Background = SolidBrush(color);
        HeaderTypeText.Text = typeLabel;
        HeaderTitleText.Text = title;
        HeaderSubText.Text = subtitle;
        if (!string.IsNullOrWhiteSpace(extra))
        {
            HeaderExtraText.Text = extra!;
            HeaderExtraBadge.Visibility = Visibility.Visible;
        }
        else
        {
            HeaderExtraBadge.Visibility = Visibility.Collapsed;
        }
    }

    private async Task AnalyzeAsync(GitHubTarget target, CancellationToken ct)
    {
        switch (target.Kind)
        {
            case TargetKind.ReleaseAsset:
                await AnalyzeReleaseAssetAsync(target, ct);
                break;
            case TargetKind.Raw:
            case TargetKind.Blob:
            case TargetKind.GistFile:
                AnalyzeDirectFile(target);
                break;
            case TargetKind.Archive:
                AnalyzeArchive(target);
                break;
            case TargetKind.Tree:
                AnalyzeTree(target);
                break;
            case TargetKind.Gist:
                await AnalyzeGistAsync(target, ct);
                break;
            case TargetKind.Repo:
                await AnalyzeRepoAsync(target, ct);
                break;
            case TargetKind.ReleasePage:
                await AnalyzeReleasePageAsync(target, ct);
                break;
            case TargetKind.WebPage:
                HideLoading();
                ResultPanel.Visibility = Visibility.Collapsed;
                ShowError("没有可下载的文件",
                    $"{target.Owner}/{target.Repo} 的这个页面没有附件。可打开原网页，或粘贴仓库主页、Release、Raw 链接。",
                    null, target.OriginalUrl);
                return;
            default:
                HideLoading();
                ShowError("暂不支持的链接", "请粘贴 Release 附件、仓库主页、源码包、Raw 或 Gist 链接。", null, target.OriginalUrl);
                return;
        }

        if (ct.IsCancellationRequested) return;
        FinishAndShow();
    }

    private void FinishAndShow()
    {
        HideLoading();
        ResultPanel.Visibility = Visibility.Visible;

        int i = 0;
        void Step(FrameworkElement el)
        {
            if (el.Visibility == Visibility.Visible) AnimateIn(el, 22 + (i++) * 58);
        }
        Step(HeaderCard);
        Step(NoticeBar);
        Step(SingleSection);
        Step(ReleaseSection);
        Step(SourceSection);
        Step(CloneSection);
        Step(ResultSafetyFooter);

        MainScroll.ScrollToTop();

        // 布局完成后平滑滚动到结果头部，让通道列表直接进入视野
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (ResultPanel.Visibility != Visibility.Visible) return;
                MainScroll.UpdateLayout();
                var pos = ResultPanel.TranslatePoint(new Point(0, 0), MainScroll);
                var target = Math.Max(0, MainScroll.VerticalOffset + pos.Y - 8);
                Controls.SmoothScroll.AnimateTo(MainScroll, target, 620);
            }
            catch
            {
                // ignore
            }
        }), DispatcherPriority.ContextIdle);

        if (_singleChannels.Count > 0)
        {
            var token = _healthCts?.Token ?? CancellationToken.None;
            _ = TestChannelsAsync(_singleChannels, true, token);
        }
    }

    // ===================== 各类目标的解析 =====================

    private void AnalyzeDirectFile(GitHubTarget target)
    {
        var isGist = target.Kind == TargetKind.GistFile;
        var fileName = !string.IsNullOrWhiteSpace(target.DisplayName)
            ? target.DisplayName!
            : Formats.FileNameFromUrl(target.RawUrl ?? target.OriginalUrl);

        string label, subtitle, glyph, color;
        if (isGist)
        {
            var owner = string.IsNullOrWhiteSpace(target.Owner) ? "" : target.Owner + " · ";
            label = "Gist 文件";
            subtitle = $"{owner}Gist {ShortId(target.GistId)}";
            glyph = "\uE943";
            color = "#AF52DE";
        }
        else if (target.Kind == TargetKind.Raw)
        {
            label = "Raw 文件";
            subtitle = $"{target.Owner}/{target.Repo}" + (string.IsNullOrWhiteSpace(target.Ref) ? "" : $" · {target.Ref}");
            glyph = "\uE7C3";
            color = "#34C759";
        }
        else
        {
            label = "文件";
            subtitle = $"{target.Owner}/{target.Repo}" + (string.IsNullOrWhiteSpace(target.Ref) ? "" : $" · {target.Ref}");
            glyph = "\uE7C3";
            color = "#34C759";
        }

        SetHeader(glyph, label, fileName, subtitle, color);

        var options = ChannelBuilder.ForFile(target, _settings.Mirrors);
        _singleChannels = options.Select(o => MakeChannel(o, fileName, null)).ToList();
        SingleChannelsList.ItemsSource = _singleChannels;
        SingleSection.Visibility = Visibility.Visible;
        SingleSectionTitle.Text = "下载通道";
        SingleSectionSub.Text = "吞吐测速中…";
    }

    private void AnalyzeArchive(GitHubTarget target)
    {
        var fileName = !string.IsNullOrWhiteSpace(target.DisplayName)
            ? target.DisplayName!
            : Formats.FileNameFromUrl(target.OriginalUrl);

        var subtitle = $"{target.Owner}/{target.Repo}" + (string.IsNullOrWhiteSpace(target.Ref) ? "" : $" · {target.Ref}");
        SetHeader("\uE8B7", "源码包", fileName, subtitle, "#FF9F0A");

        var options = ChannelBuilder.ForFile(target, _settings.Mirrors);
        _singleChannels = options.Select(o => MakeChannel(o, fileName, null)).ToList();
        SingleChannelsList.ItemsSource = _singleChannels;
        SingleSection.Visibility = Visibility.Visible;
        SingleSectionTitle.Text = "下载通道";
        SingleSectionSub.Text = "吞吐测速中…";
    }

    private async Task AnalyzeReleaseAssetAsync(GitHubTarget target, CancellationToken ct)
    {
        var fileName = !string.IsNullOrWhiteSpace(target.AssetName)
            ? target.AssetName!
            : Formats.FileNameFromUrl(target.OriginalUrl);

        SetHeader("\uE896", "Release 附件", fileName,
            $"{target.Owner}/{target.Repo}",
            "#007AFF", target.Tag);

        var options = ChannelBuilder.ForFile(target, _settings.Mirrors);
        var channels = options.Select(o => MakeChannel(o, fileName, null)).ToList();
        _singleChannels = channels;
        SingleChannelsList.ItemsSource = channels;
        SingleSection.Visibility = Visibility.Visible;
        SingleSectionTitle.Text = "下载通道";
        SingleSectionSub.Text = "吞吐测速中…";

        // 优先拿到官方大小与 SHA-256 后再允许开始下载，避免“摘要还没查到就抢先下载成未验证”。
        if (!string.IsNullOrWhiteSpace(target.Tag))
        {
            using var enrichCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            enrichCts.CancelAfter(TimeSpan.FromSeconds(5));
            await EnrichAssetSizeAsync(target, fileName, channels, enrichCts.Token);
        }

        await Task.CompletedTask;
    }

    private async Task EnrichAssetSizeAsync(GitHubTarget target, string fileName, List<ChannelViewModel> channels, CancellationToken ct)
    {
        try
        {
            var rel = await _api.GetReleaseByTagAsync(target.Owner, target.Repo, target.Tag ?? "", _settings.Mirrors, ct);
            if (ct.IsCancellationRequested) return;
            var asset = rel.Assets.FirstOrDefault(a => string.Equals(a.Name, fileName, StringComparison.OrdinalIgnoreCase))
                        ?? rel.Assets.FirstOrDefault(a => string.Equals(a.Name, target.AssetName, StringComparison.OrdinalIgnoreCase));
            if (asset == null) return;

            var digest = asset.Sha256;
            foreach (var c in channels)
            {
                if (asset.Size > 0) c.ExpectedSize = asset.Size;
                if (!string.IsNullOrEmpty(digest)) c.ExpectedSha256 = digest;
            }
            if (ct.IsCancellationRequested) return;
            if (asset.Size > 0)
            {
                HeaderSubText.Text = $"{target.Owner}/{target.Repo} · {Formats.Bytes(asset.Size)}"
                    + (string.IsNullOrEmpty(digest) ? "" : " · 官方 SHA-256 可用");
            }
        }
        catch (OperationCanceledException)
        {
            // ignore
        }
        catch
        {
            // 查询大小失败不影响下载
        }
    }

    private void AnalyzeTree(GitHubTarget target)
    {
        var refName = string.IsNullOrWhiteSpace(target.Ref) ? "HEAD" : target.Ref!;
        SetHeader("\uE8B7", "目录", $"{target.Owner}/{target.Repo}", refName, "#FF9F0A");

        var archive = ChannelBuilder.ArchiveFromRef(target.Owner, target.Repo, refName);
        var vm = BuildAssetVm(archive.DisplayName, "ZIP",
            ChannelBuilder.ForFile(archive, _settings.Mirrors), null);
        _sourceAssets = new List<AssetViewModel> { vm };
        SourceList.ItemsSource = _sourceAssets;
        SourceSection.Visibility = Visibility.Visible;
        SourceSectionSub.Text = "1 个 ZIP";

        _cloneChannels = ChannelBuilder.ForClone(target.Owner, target.Repo, _settings.Mirrors)
            .Select(o => new ChannelViewModel(o)).ToList();
        CloneList.ItemsSource = _cloneChannels;
        CloneSection.Visibility = Visibility.Visible;
        CloneSectionSub.Text = $"{_cloneChannels.Count} 个通道";
    }

    private async Task AnalyzeGistAsync(GitHubTarget target, CancellationToken ct)
    {
        LoadingTitle.Text = "正在读取 Gist…";
        LoadingDetail.Text = ShortId(target.GistId);

        var mirrors = _settings.Mirrors.ToList();
        var gist = await _api.GetGistAsync(target.GistId ?? "", mirrors, ct);
        ct.ThrowIfCancellationRequested();

        var files = gist.Files.Values
            .Where(f => !string.IsNullOrWhiteSpace(f.RawUrl))
            .OrderBy(f => f.Filename, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (files.Count == 0)
            throw new GitHubApiException(GitHubApiErrorKind.NotFound, "Gist 中没有文件。");

        var ownerLogin = string.IsNullOrWhiteSpace(gist.Owner?.Login) ? target.Owner : gist.Owner!.Login;
        var title = string.IsNullOrWhiteSpace(gist.Description) ? $"Gist {ShortId(target.GistId)}" : gist.Description!.Trim();
        SetHeader("\uE943", "Gist", title,
            $"{ownerLogin} · {files.Count} 个文件",
            "#AF52DE");

        var assets = new List<AssetViewModel>();
        foreach (var f in files)
        {
            var ft = new GitHubTarget
            {
                Kind = TargetKind.GistFile,
                OriginalUrl = f.RawUrl,
                RawUrl = f.RawUrl,
                Owner = ownerLogin,
                Repo = target.GistId ?? "",
                GistId = target.GistId,
                DisplayName = f.Filename
            };
            var meta = f.Size > 0 ? Formats.Bytes(f.Size) : "";
            assets.Add(BuildAssetVm(f.Filename, meta, ChannelBuilder.ForFile(ft, mirrors), f.Size > 0 ? f.Size : null));
        }
        _releaseAssets = assets;
        ReleaseAssetsList.ItemsSource = assets;
        ReleaseSection.Visibility = Visibility.Visible;
        ReleaseSectionTitle.Text = "Gist 文件";
        ReleaseTagBadge.Visibility = Visibility.Collapsed;
        ReleaseSectionSub.Text = $"{files.Count} 个文件";
    }

    private async Task AnalyzeRepoAsync(GitHubTarget target, CancellationToken ct)
    {
        LoadingTitle.Text = "正在读取仓库…";
        LoadingDetail.Text = $"{target.Owner}/{target.Repo}";

        var mirrors = _settings.Mirrors.ToList();
        var repoTask = _api.GetRepoAsync(target.Owner, target.Repo, mirrors, ct);

        ReleaseInfo? rel = null;
        string? relError = null;
        try
        {
            rel = await _api.GetLatestReleaseAsync(target.Owner, target.Repo, mirrors, ct);
        }
        catch (GitHubApiException ex)
        {
            if (ct.IsCancellationRequested) throw;
            relError = ex.Message;
        }

        var repo = await repoTask;
        ct.ThrowIfCancellationRequested();

        var metaBits = new List<string>();
        if (!string.IsNullOrWhiteSpace(repo.Language)) metaBits.Add(repo.Language!);
        metaBits.Add("★ " + Formats.Count(repo.StargazersCount));
        metaBits.Add(repo.DefaultBranch);
        SetHeader("\uE774", "仓库", $"{target.Owner}/{target.Repo}",
            string.Join(" · ", metaBits), "#1D1D1F");

        if (relError != null)
            ShowNotice("Release 信息不可用，已提供源码与克隆");
        else if (rel == null)
            ShowNotice("暂无 Release，已提供源码与克隆");
        else if (rel.Assets.Count == 0)
            ShowNotice("最新 Release 没有附件，已提供源码与克隆");

        BuildRepoSections(target.Owner, target.Repo, repo.DefaultBranch, rel, isTagPage: false, tag: null, mirrors);
    }

    private async Task AnalyzeReleasePageAsync(GitHubTarget target, CancellationToken ct)
    {
        var isTag = !string.IsNullOrWhiteSpace(target.Tag);
        LoadingTitle.Text = "正在读取 Release…";
        LoadingDetail.Text = $"{target.Owner}/{target.Repo}" + (isTag ? $" · {target.Tag}" : "");

        var mirrors = _settings.Mirrors.ToList();
        ReleaseInfo? rel = null;
        string? notice = null;

        if (isTag)
        {
            try
            {
                rel = await _api.GetReleaseByTagAsync(target.Owner, target.Repo, target.Tag!, mirrors, ct);
            }
            catch (GitHubApiException ex) when (ex.Kind == GitHubApiErrorKind.NotFound)
            {
                notice = "该标签没有 Release，已提供源码与克隆";
            }
        }
        else
        {
            rel = await _api.GetLatestReleaseAsync(target.Owner, target.Repo, mirrors, ct);
            if (rel == null) notice = "暂无 Release，已提供源码与克隆";
        }
        ct.ThrowIfCancellationRequested();

        var defaultBranch = "main";
        if (!isTag)
        {
            var repo = await _api.GetRepoAsync(target.Owner, target.Repo, mirrors, ct);
            defaultBranch = string.IsNullOrWhiteSpace(repo.DefaultBranch) ? "main" : repo.DefaultBranch;
        }
        ct.ThrowIfCancellationRequested();

        string subtitle;
        if (rel != null)
        {
            var bits = new List<string> { $"{rel.Assets.Count} 个附件" };
            var when = Formats.RelativeDate(rel.PublishedAt ?? rel.CreatedAt);
            if (when.Length > 0) bits.Add(when);
            if (rel.Prerelease) bits.Add("预发布");
            subtitle = string.Join(" · ", bits);
        }
        else
        {
            subtitle = "暂无 Release";
        }

        SetHeader("\uE734", "Release", $"{target.Owner}/{target.Repo}", subtitle,
            "#AF52DE", rel?.TagName ?? target.Tag);

        if (notice != null) ShowNotice(notice);
        else if (rel != null && rel.Assets.Count == 0)
            ShowNotice("该 Release 没有附件，可直接下载源码");

        BuildRepoSections(target.Owner, target.Repo, defaultBranch, rel, isTag, target.Tag, mirrors);
    }

    private void BuildRepoSections(string owner, string repo, string defaultBranch, ReleaseInfo? rel,
        bool isTagPage, string? tag, List<MirrorConfig> mirrors)
    {
        // 1) Release 附件
        if (rel != null && rel.Assets.Count > 0)
        {
            var assets = new List<AssetViewModel>();
            foreach (var a in rel.Assets)
            {
                if (string.IsNullOrWhiteSpace(a.Name) || string.IsNullOrWhiteSpace(a.BrowserDownloadUrl)) continue;
                var meta = a.Size > 0 ? Formats.Bytes(a.Size) : "";
                var options = ChannelBuilder.ForFile(new GitHubTarget
                {
                    Kind = TargetKind.ReleaseAsset, OriginalUrl = a.BrowserDownloadUrl,
                    Owner = owner, Repo = repo, Tag = rel.TagName, AssetName = a.Name, DisplayName = a.Name
                }, mirrors);
                assets.Add(BuildAssetVm(a.Name, meta, options, a.Size > 0 ? a.Size : null, a.Sha256));
            }

            if (assets.Count > 0)
            {
                _releaseAssets = assets;
                ReleaseAssetsList.ItemsSource = assets;
                ReleaseSection.Visibility = Visibility.Visible;
                ReleaseSectionTitle.Text = "Release 附件";
                ReleaseTagBadge.Visibility = Visibility.Visible;
                ReleaseTagText.Text = rel.TagName;
                ReleaseSectionSub.Text = rel.Prerelease ? $"{assets.Count} 个附件 · 预发布" : $"{assets.Count} 个附件";
            }
        }

        // 2) 源码包
        var sourceItems = new List<AssetViewModel>();
        if (isTagPage && !string.IsNullOrWhiteSpace(tag))
        {
            var tagArchive = ChannelBuilder.ArchiveFromTag(owner, repo, tag!);
            sourceItems.Add(BuildAssetVm(tagArchive.DisplayName, "ZIP",
                ChannelBuilder.ForFile(tagArchive, mirrors), null));
        }
        else
        {
            var branch = string.IsNullOrWhiteSpace(defaultBranch) ? "main" : defaultBranch;
            var branchArchive = ChannelBuilder.ArchiveFromBranch(owner, repo, branch);
            sourceItems.Add(BuildAssetVm(branchArchive.DisplayName, "ZIP",
                ChannelBuilder.ForFile(branchArchive, mirrors), null));
            if (rel != null && !string.IsNullOrWhiteSpace(rel.TagName))
            {
                var tagArchive = ChannelBuilder.ArchiveFromTag(owner, repo, rel.TagName);
                sourceItems.Add(BuildAssetVm(tagArchive.DisplayName, "ZIP",
                    ChannelBuilder.ForFile(tagArchive, mirrors), null));
            }
        }
        _sourceAssets = sourceItems;
        SourceList.ItemsSource = sourceItems;
        SourceSection.Visibility = Visibility.Visible;
        SourceSectionSub.Text = $"{sourceItems.Count} 个 ZIP";

        // 3) git clone
        _cloneChannels = ChannelBuilder.ForClone(owner, repo, mirrors)
            .Select(o => new ChannelViewModel(o)).ToList();
        CloneList.ItemsSource = _cloneChannels;
        CloneSection.Visibility = Visibility.Visible;
        CloneSectionSub.Text = $"{_cloneChannels.Count} 个通道";
    }

    private static ChannelViewModel MakeChannel(
        ChannelOption opt, string fileName, long? expectedSize, string? expectedSha256 = null) =>
        new(opt)
        {
            FileName = fileName,
            ExpectedSize = expectedSize,
            ExpectedSha256 = expectedSha256
        };

    private static AssetViewModel BuildAssetVm(
        string? name, string meta, IEnumerable<ChannelOption> options,
        long? expectedSize, string? expectedSha256 = null)
    {
        var safeName = string.IsNullOrWhiteSpace(name) ? "download.bin" : name!.Trim();
        var list = options.ToList();
        var links = string.Join("\n", list.Where(o => o.Command == null).Select(o => $"{o.Name}: {o.Url}"));
        var vm = new AssetViewModel { Name = safeName, MetaText = meta, AllLinksText = links };
        foreach (var o in list)
        {
            if (o.Command != null) continue;
            vm.Channels.Add(MakeChannel(o, safeName, expectedSize, expectedSha256));
        }
        return vm;
    }

    // ===================== 通道测速 =====================

    private static string FormatMs(long ms) => ms < 1000 ? $"{ms} ms" : $"{ms / 1000.0:0.00} s";

    private static List<ChannelViewModel> RankedAvailable(IEnumerable<ChannelViewModel> channels) =>
        channels.Where(c => !c.IsCommand && c.Status == ChannelStatus.Available)
            .OrderByDescending(c => c.ThroughputBps)
            .ThenBy(c => c.ElapsedMs)
            .ToList();

    private static string FastestSummary(ChannelViewModel fastest)
    {
        var speed = fastest.ThroughputBps > 0 ? Formats.Speed(fastest.ThroughputBps) : "吞吐未知";
        return $"最快 {fastest.Name} · {speed} · 首字节 {FormatMs(fastest.ElapsedMs)}";
    }

    private void UpdateSingleSummary(IEnumerable<ChannelViewModel> channels)
    {
        var all = channels.Where(c => !c.IsCommand).ToList();
        if (all.Any(c => c.Status == ChannelStatus.Checking))
        {
            SingleSectionSub.Text = "吞吐测速中…";
            return;
        }
        var best = RankedAvailable(all).FirstOrDefault();
        SingleSectionSub.Text = best == null ? "测速失败" : FastestSummary(best);
    }

    private async Task TestChannelsAsync(
        IReadOnlyList<ChannelViewModel> channels, bool isSingle, CancellationToken ct,
        bool onlyUnknown = false)
    {
        var all = channels.Where(c => !c.IsCommand).ToList();
        var testable = onlyUnknown
            ? all.Where(c => c.Status == ChannelStatus.Unknown).ToList()
            : all;
        if (testable.Count == 0)
        {
            RecomputeFastest(all);
            if (isSingle) UpdateSingleSummary(all);
            return;
        }

        foreach (var c in testable)
        {
            c.IsFastest = false;
            c.BeginChecking();
        }
        if (isSingle) SingleSectionSub.Text = "吞吐测速中…";

        using var gate = new SemaphoreSlim(4);
        var tasks = testable.Select(async c =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(true);
            try
            {
                if (ct.IsCancellationRequested) return;
                var r = await _health.CheckAsync(c.Url, ct).ConfigureAwait(true);
                if (ct.IsCancellationRequested) return;
                c.SetResult(r);
            }
            catch (OperationCanceledException)
            {
                // 被取消
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            // ignore
        }

        if (ct.IsCancellationRequested) return;

        RecomputeFastest(all);
        if (isSingle) UpdateSingleSummary(all);
    }

    private IList<ChannelViewModel>? FindChannelGroup(ChannelViewModel ch)
    {
        if (_singleChannels.Contains(ch)) return _singleChannels;
        foreach (var a in _releaseAssets)
            if (a.Channels.Contains(ch)) return a.Channels;
        foreach (var a in _sourceAssets)
            if (a.Channels.Contains(ch)) return a.Channels;
        return null;
    }

    private static ChannelViewModel? RecomputeFastest(IEnumerable<ChannelViewModel>? group)
    {
        if (group == null) return null;
        var list = group.ToList();
        foreach (var c in list) c.IsFastest = false;
        var best = RankedAvailable(list).FirstOrDefault();
        if (best != null) best.IsFastest = true;
        return best;
    }

    private async void OnCheckChannelClick(object sender, RoutedEventArgs e)
    {
        if (GetTag<ChannelViewModel>(sender) is not { } ch || ch.IsCommand) return;
        if (ch.Status == ChannelStatus.Checking) return;

        var group = FindChannelGroup(ch);
        ch.IsFastest = false;
        ch.BeginChecking();

        ProbeResult r;
        try
        {
            r = await _health.CheckAsync(ch.Url);
        }
        catch (Exception ex)
        {
            r = new ProbeResult(false, 0, 0, 0, 0, false, null, null, null,
                ex.Message, ProbeFailureKind.Network);
        }

        ch.SetResult(r);
        RecomputeFastest(group);

        if (group != null && ReferenceEquals(group, _singleChannels))
            UpdateSingleSummary(_singleChannels);

        ShowToast(r.Ok
                ? $"{ch.Name} · {Formats.Speed(r.BytesPerSecond)} · 首字节 {FormatMs(r.TtfbMs)}"
                : $"{ch.Name} 不可用",
            r.Ok ? ToastKind.Success : ToastKind.Error);
    }

    private async void OnTestAllSingleClick(object sender, RoutedEventArgs e)
    {
        if (_singleChannels.Count == 0) return;
        CancelAllHealth();
        _healthCts = new CancellationTokenSource();
        await TestChannelsAsync(_singleChannels, true, _healthCts.Token);
    }

    // ===================== 复制 / 展开 / 开始下载 =====================

    private async void OnCopyChannelClick(object sender, RoutedEventArgs e)
    {
        if (GetTag<ChannelViewModel>(sender) is { } ch)
            await CopyTextAsync(ch.Option.Command ?? ch.Url);
    }

    private async void OnCopyCloneClick(object sender, RoutedEventArgs e)
    {
        if (GetTag<ChannelViewModel>(sender) is { } ch)
            await CopyTextAsync(ch.Option.Command ?? ch.Url, "已复制命令");
    }

    private async void OnCopyAssetLinksClick(object sender, RoutedEventArgs e)
    {
        if (GetTag<AssetViewModel>(sender) is not { } vm) return;
        var count = vm.Channels.Count(c => !c.IsCommand);
        await CopyTextAsync(vm.AllLinksText, $"{count} 条链接已复制");
    }

    private void OnToggleAssetClick(object sender, RoutedEventArgs e)
    {
        if (GetTag<AssetViewModel>(sender) is not { } vm) return;
        vm.IsExpanded = !vm.IsExpanded;
        if (vm.IsExpanded)
        {
            // 多附件页面只在用户展开某张卡片时对该附件的通道做真实吞吐检测，避免一次请求几十个文件。
            var token = _healthCts?.Token ?? CancellationToken.None;
            _ = TestChannelsAsync(vm.Channels, false, token, onlyUnknown: true);
        }
    }

    private async void OnCopyAllSingleClick(object sender, RoutedEventArgs e)
    {
        if (_singleChannels.Count == 0) return;
        var links = _singleChannels.Where(c => !c.IsCommand).Select(c => $"{c.Name}: {c.Url}");
        await CopyTextAsync(string.Join("\n", links), "全部链接已复制");
    }

    private void OnDownloadChannelClick(object sender, RoutedEventArgs e)
    {
        if (GetTag<ChannelViewModel>(sender) is { } ch) StartDownload(ch);
    }

    private async void OnPillClick(object sender, RoutedEventArgs e)
    {
        if (GetTag<ChannelViewModel>(sender) is not { } ch) return;
        if (ch.IsCommand) await CopyTextAsync(ch.Option.Command, "已复制命令");
        else StartDownload(ch);
    }

    private void StartDownload(ChannelViewModel ch)
    {
        if (ch.IsCommand || string.IsNullOrEmpty(ch.FileName)) return;

        var group = FindChannelGroup(ch) ?? new[] { ch };
        var candidates = new List<DownloadCandidate> { ToCandidate(ch) };

        if (_settings.AutoFallback)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ch.Url };
            // 其他镜像按本次实测吞吐排序；未测的排在测过的之后；失败通道不再盲目重试。
            foreach (var c in group
                         .Where(c => !c.IsCommand && !c.IsDirect && c.Status != ChannelStatus.Failed)
                         .OrderByDescending(c => c.ThroughputBps)
                         .ThenBy(c => c.ElapsedMs))
            {
                if (seen.Add(c.Url)) candidates.Add(ToCandidate(c));
            }
            // 直连始终放在最后
            foreach (var c in group)
            {
                if (c.IsCommand || !c.IsDirect || c.Status == ChannelStatus.Failed) continue;
                if (seen.Add(c.Url)) candidates.Add(ToCandidate(c));
            }
        }

        try
        {
            var task = _downloads.Enqueue(ch.FileName, candidates, ch.ExpectedSize, ch.ExpectedSha256);
            OpenDrawer(DownloadsDrawer);
            ShowToast("开始下载", ToastKind.Success);
        }
        catch (Exception ex)
        {
            ShowToast("无法开始下载：" + ex.Message, ToastKind.Error);
        }
    }

    private static DownloadCandidate ToCandidate(ChannelViewModel c) =>
        new(c.Name, c.Url, c.ThroughputBps, c.SupportsRange, c.TotalBytes, c.ETag);
}
