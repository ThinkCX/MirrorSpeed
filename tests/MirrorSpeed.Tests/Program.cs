using System.IO;
using System.Text;
using System.Text.Json;
using MirrorSpeed.Models;
using MirrorSpeed.Services;
using MirrorSpeed.ViewModels;

namespace MirrorSpeed.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static void Check(bool condition, string name)
    {
        if (condition) { _passed++; Console.WriteLine($"  [PASS] {name}"); }
        else { _failed++; Console.WriteLine($"  [FAIL] {name}"); }
    }

    private static void Section(string title) => Console.WriteLine($"\n== {title} ==");

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        TestParser();
        TestChannelBuilder();
        TestSettingsRoundTrip();
        await TestApiAsync();
        await TestHealthAsync();
        await TestDownloaderAsync();
        Console.WriteLine($"\n==== 结果: {_passed} 通过, {_failed} 失败 ====");
        return _failed == 0 ? 0 : 1;
    }

    private static void TestParser()
    {
        Section("链接解析");
        var t = GitHubLinkParser.Parse("https://github.com/BurntSushi/ripgrep/releases/download/14.1.1/ripgrep-14.1.1-x86_64-pc-windows-msvc.zip");
        Check(t is { Kind: TargetKind.ReleaseAsset, Owner: "BurntSushi", Repo: "ripgrep", Tag: "14.1.1" }, "Release 附件");
        Check(t?.AssetName == "ripgrep-14.1.1-x86_64-pc-windows-msvc.zip", "附件文件名");

        t = GitHubLinkParser.Parse("github.com/octocat/Hello-World");
        Check(t is { Kind: TargetKind.Repo, Owner: "octocat", Repo: "Hello-World", NeedsApi: true }, "仓库主页（无协议）");

        t = GitHubLinkParser.Parse("https://github.com/octocat/Hello-World/releases");
        Check(t is { Kind: TargetKind.ReleasePage, Tag: null }, "releases 页面");

        t = GitHubLinkParser.Parse("https://github.com/owner/repo/releases/tag/v1.2.3");
        Check(t is { Kind: TargetKind.ReleasePage, Tag: "v1.2.3" }, "指定 tag 的 Release 页面");

        t = GitHubLinkParser.Parse("https://github.com/owner/repo/releases/tag/release%2F1.0");
        Check(t is { Kind: TargetKind.ReleasePage, Tag: "release/1.0" }, "带斜杠的 tag（URL 编码）");

        t = GitHubLinkParser.Parse("https://raw.githubusercontent.com/owner/repo/main/src/app.cs");
        Check(t is { Kind: TargetKind.Raw, Ref: "main", Path: "src/app.cs", RawUrl: "https://raw.githubusercontent.com/owner/repo/main/src/app.cs" }, "raw 文件");

        t = GitHubLinkParser.Parse("https://github.com/owner/repo/blob/main/docs/readme%20cn.md?plain=1");
        Check(t is { Kind: TargetKind.Blob, Ref: "main", Path: "docs/readme cn.md", RawUrl: "https://raw.githubusercontent.com/owner/repo/main/docs/readme%20cn.md" }, "blob 页面转 raw");

        t = GitHubLinkParser.Parse("https://github.com/owner/repo/raw/main/a.txt");
        Check(t is { Kind: TargetKind.Raw, DisplayName: "a.txt" }, "github /raw 链接");

        t = GitHubLinkParser.Parse("https://github.com/owner/repo/archive/refs/heads/main.zip");
        Check(t is { Kind: TargetKind.Archive, Ref: "main", DisplayName: "main.zip" }, "分支源码包");

        t = GitHubLinkParser.Parse("https://github.com/owner/repo/archive/refs/tags/v2.0.tar.gz");
        Check(t is { Kind: TargetKind.Archive, Ref: "v2.0" }, "tag 源码包");

        t = GitHubLinkParser.Parse("https://github.com/owner/repo/tree/dev");
        Check(t is { Kind: TargetKind.Tree, Ref: "dev" }, "tree 分支页面");

        t = GitHubLinkParser.Parse("https://github.com/owner/repo/issues/12");
        Check(t is { Kind: TargetKind.WebPage, Owner: "owner", Repo: "repo" }, "issues 识别为网页");

        t = GitHubLinkParser.Parse("https://gist.github.com/octocat/6cad326836d38bd3a7ae");
        Check(t is { Kind: TargetKind.Gist, Owner: "octocat", GistId: "6cad326836d38bd3a7ae" }, "Gist 页面");

        t = GitHubLinkParser.Parse("看看这个 https://github.com/octocat/Hello-World/releases/download/v1.0/a.zip，帮我下载");
        Check(t is { Kind: TargetKind.ReleaseAsset, Tag: "v1.0" }, "从整段文字中提取链接");

        Check(GitHubLinkParser.Parse("https://example.com/a.zip") == null, "非 GitHub 链接返回 null");
        Check(GitHubLinkParser.Parse("hello world") == null, "无效文本返回 null");
        Check(GitHubLinkParser.Parse("") == null, "空字符串返回 null");
    }

    private static void TestChannelBuilder()
    {
        Section("通道匹配");
        var mirrors = DefaultMirrors.Create();

        var release = GitHubLinkParser.Parse("https://github.com/owner/repo/releases/download/v1.0/app.zip")!;
        var ch = ChannelBuilder.ForFile(release, mirrors);
        Check(ch.Count == 9, $"Release 通道数 = 9（8 镜像 + 直连），实际 {ch.Count}");
        Check(ch.All(c => !c.Name.Contains("tvv")), "不支持 Release 的镜像被排除");
        Check(ch.Any(c => c.Url == "https://gh-proxy.com/https://github.com/owner/repo/releases/download/v1.0/app.zip"), "前缀拼接正确");
        Check(ch[^1].IsDirect && ch[^1].Url == release.OriginalUrl, "直连排在最后");

        var raw = GitHubLinkParser.Parse("https://raw.githubusercontent.com/owner/repo/main/a.txt")!;
        ch = ChannelBuilder.ForFile(raw, mirrors);
        Check(ch.Any(c => c.Name == "jsDelivr" && c.Url == "https://cdn.jsdelivr.net/gh/owner/repo@main/a.txt"), "raw 附带 jsDelivr");

        var blob = GitHubLinkParser.Parse("https://github.com/owner/repo/blob/dev/dir/hello%20world.js")!;
        ch = ChannelBuilder.ForFile(blob, mirrors);
        Check(ch.Any(c => c.Url == "https://cdn.jsdelivr.net/gh/owner/repo@dev/dir/hello%20world.js"), "blob 的 jsDelivr 路径编码正确");
        Check(ch[^1].Url == "https://raw.githubusercontent.com/owner/repo/dev/dir/hello%20world.js", "blob 直连使用 raw 地址");

        var clone = ChannelBuilder.ForClone("owner", "repo", mirrors);
        Check(clone.Count == 8, $"clone 通道数 = 8（7 镜像 + 直连），实际 {clone.Count}");
        Check(clone.All(c => c.Command != null && c.Command.StartsWith("git clone https://")), "clone 命令格式正确");
        Check(clone.Any(c => c.Url == "https://fastgit.cc/https://github.com/owner/repo.git"), "clone 前缀拼接正确");

        var zip = ChannelBuilder.ArchiveFromBranch("owner", "repo", "feature/x");
        Check(zip.Kind == TargetKind.Archive && zip.OriginalUrl == "https://github.com/owner/repo/archive/refs/heads/feature/x.zip", "分支源码包 URL");
        var tagZip = ChannelBuilder.ArchiveFromTag("owner", "repo", "v1.0.0");
        Check(tagZip.OriginalUrl == "https://github.com/owner/repo/archive/refs/tags/v1.0.0.zip", "tag 源码包 URL");
    }

    private static void TestSettingsRoundTrip()
    {
        Section("配置序列化");
        var s = SettingsService.CreateDefault();
        var json = JsonSerializer.Serialize(s, SettingsService.JsonOpts);
        var back = JsonSerializer.Deserialize<AppSettings>(json, SettingsService.JsonOpts);
        Check(back != null && back.Mirrors.Count == 9, "配置可往返序列化");
        Check(back!.Mirrors.First(m => m.Id == "gh-proxy-com").Api, "镜像能力字段保留");
        Check(json.Contains("\"prefix\": \"https://gh-proxy.com/\""), "camelCase JSON 字段");
        Check(DefaultMirrors.Create().Count == 9, "内置 9 个镜像");
    }

    private static async Task TestApiAsync()
    {
        Section("GitHub API");
        var api = new GitHubApiService();
        var mirrors = DefaultMirrors.Create();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        try
        {
            var rel = await api.GetLatestReleaseAsync("BurntSushi", "ripgrep", mirrors, cts.Token);
            Check(rel != null && rel.Assets.Count > 0, $"读取最新 Release（tag={rel?.TagName}, 附件={rel?.Assets.Count}）");
            Check(rel != null && rel.Assets.Any(a => a.Name.Contains("x86_64-pc-windows-msvc.zip") && a.Size > 0), "Release 附件包含大小信息");

            var repo = await api.GetRepoAsync("octocat", "Hello-World", mirrors, cts.Token);
            Check(repo.DefaultBranch == "master" || repo.DefaultBranch == "main", $"读取仓库信息（default_branch={repo.DefaultBranch}）");

            var tagRel = await api.GetReleaseByTagAsync("BurntSushi", "ripgrep", "14.1.1", mirrors, cts.Token);
            Check(tagRel.TagName == "14.1.1", "按 tag 读取 Release");

            bool notFound = false;
            try { await api.GetReleaseByTagAsync("BurntSushi", "ripgrep", "definitely-not-a-tag-xyz", mirrors, cts.Token); }
            catch (GitHubApiException ex) when (ex.Kind == GitHubApiErrorKind.NotFound) { notFound = true; }
            Check(notFound, "不存在的 tag 抛出 NotFound");
        }
        catch (Exception ex)
        {
            Check(false, "API 测试异常: " + ex.Message);
        }
    }

    private static async Task TestHealthAsync()
    {
        Section("可用性检测");
        var health = new HealthCheckService();
        var r1 = await health.CheckAsync("https://fastgit.cc/https://raw.githubusercontent.com/octocat/Hello-World/master/README");
        Check(r1.Ok, $"fastgit.cc 检测通过（{r1.ElapsedMs} ms）");
        var r2 = await health.CheckAsync("https://gh-proxy.com/https://raw.githubusercontent.com/octocat/Hello-World/master/README");
        Check(r2.Ok, $"gh-proxy 检测通过（{r2.ElapsedMs} ms）");
        var r3 = await health.CheckAsync("https://gh-proxy.com/https://raw.githubusercontent.com/octocat/Hello-World/master/definitely-missing-file-xyz");
        Check(!r3.Ok, $"不存在的文件检测失败（{r3.Error}）");
    }

    private static async Task TestDownloaderAsync()
    {
        Section("内置下载器");
        var tmp = Path.Combine(Path.GetTempPath(), "MirrorSpeedTests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        var settings = new AppSettings { DownloadDir = tmp, AutoFallback = true, Mirrors = DefaultMirrors.Create() };
        var mgr = new DownloadManager(() => settings);

        // 1) 正常通过镜像下载
        var okUrl = "https://fastgit.cc/https://raw.githubusercontent.com/octocat/Hello-World/master/README";
        var okUrl2 = "https://gh-proxy.com/https://raw.githubusercontent.com/octocat/Hello-World/master/README";
        var okUrl3 = "https://g.blfrp.cn/https://raw.githubusercontent.com/octocat/Hello-World/master/README";
        var t1 = mgr.Enqueue("readme.txt", new[]
        {
            new DownloadCandidate("fastgit.cc", okUrl),
            new DownloadCandidate("gh-proxy", okUrl2),
            new DownloadCandidate("blfrp", okUrl3)
        }, null);
        var done = await WaitAsync(t1, 30);
        Check(done && t1.Status == DownloadStatus.Completed, $"镜像下载完成（status={t1.Status}, err={t1.ErrorMessage}）");
        Check(File.Exists(t1.SavePath) && File.ReadAllText(t1.SavePath).Contains("Hello World!"), "下载内容正确");
        Check(!File.Exists(t1.PartPath), "完成后没有残留 .part 文件");

        // 2) 首选通道 404 → 自动切换备用通道
        var badUrl = "https://fastgit.cc/https://raw.githubusercontent.com/octocat/Hello-World/master/definitely-missing-xyz.txt";
        var t2 = mgr.Enqueue("fallback-test.txt", new[]
        {
            new DownloadCandidate("坏通道", badUrl),
            new DownloadCandidate("gh-proxy", okUrl2)
        }, null);
        done = await WaitAsync(t2, 40);
        Check(done && t2.Status == DownloadStatus.Completed, $"失败自动切换通道（status={t2.Status}, err={t2.ErrorMessage}）");
        Check(t2.CurrentChannel == "gh-proxy", $"当前通道已切换到 gh-proxy（实际 {t2.CurrentChannel}）");
        Check(File.Exists(t2.SavePath) && File.ReadAllText(t2.SavePath).Contains("Hello World!"), "切换后文件内容正确");

        // 3) 全部失败
        var t3 = mgr.Enqueue("all-fail.txt", new[] { new DownloadCandidate("坏通道", badUrl) }, null);
        done = await WaitAsync(t3, 30);
        Check(done && t3.Status == DownloadStatus.Failed, $"全部失败时标记为 Failed（{t3.Status}）");
        Check(!string.IsNullOrWhiteSpace(t3.ErrorMessage), $"失败原因有提示：{t3.ErrorMessage}");

        // 4) 取消后继续
        var bigUrl = "https://fastgit.cc/https://github.com/BurntSushi/ripgrep/releases/download/14.1.1/ripgrep-14.1.1-x86_64-pc-windows-msvc.zip";
        var bigPath = "https://github.com/BurntSushi/ripgrep/releases/download/14.1.1/ripgrep-14.1.1-x86_64-pc-windows-msvc.zip";
        var t4 = mgr.Enqueue("rg.zip", new[]
        {
            new DownloadCandidate("fastgit.cc", bigUrl),
            new DownloadCandidate("gh-proxy", "https://gh-proxy.com/" + bigPath),
            new DownloadCandidate("blfrp", "https://g.blfrp.cn/" + bigPath)
        }, null);
        await Task.Delay(300);
        mgr.Cancel(t4);
        await Task.Delay(900);
        Check(t4.Status == DownloadStatus.Canceled, $"取消后状态为 Canceled（实际 {t4.Status}）");
        mgr.Resume(t4);
        done = await WaitAsync(t4, 90);
        Check(done && t4.Status == DownloadStatus.Completed, $"续传并完成（status={t4.Status}, err={t4.ErrorMessage}）");
        if (t4.Status == DownloadStatus.Completed)
        {
            var fi = new FileInfo(t4.SavePath);
            var head = new byte[2];
            using (var fs = File.OpenRead(t4.SavePath)) { fs.ReadExactly(head, 0, 2); }
            Check(fi.Length > 1_000_000 && head[0] == (byte)'P' && head[1] == (byte)'K', $"续传后文件完整且为 ZIP（{fi.Length} 字节）");
        }

        // 5) 同名文件自动改名
        var t5 = mgr.Enqueue("readme.txt", new[]
        {
            new DownloadCandidate("blfrp", okUrl3),
            new DownloadCandidate("gh-proxy", okUrl2),
            new DownloadCandidate("fastgit.cc", okUrl)
        }, null);
        done = await WaitAsync(t5, 50);
        Check(done && t5.Status == DownloadStatus.Completed && t5.FileName == "readme (1).txt", $"重名文件自动改名（{t5.FileName}）");

        try { Directory.Delete(tmp, true); } catch { }
    }

    private static async Task<bool> WaitAsync(DownloadTask task, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (task.Status is DownloadStatus.Completed or DownloadStatus.Failed) return true;
            await Task.Delay(150);
        }
        return false;
    }
}
