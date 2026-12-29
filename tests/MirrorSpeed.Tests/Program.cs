using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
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

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length >= 2 && args[0] == "--clipboard-hold" && int.TryParse(args[1], out int holdMs))
            return PerformanceRegressionTests.RunClipboardHoldProcess(holdMs);
        TestParser();
        TestChannelBuilder();
        TestSettingsAndMigration();
        TestDigestFormatting();
        TestGitHubAccess();
        await TestProbeAsync();
        await TestMirrorUpdatesAsync();
        await TestSingleStreamAndIntegrityAsync();
        await TestSegmentedDownloadsAsync();
        await TestSegmentedResumeAsync();
        await TestRetryAfterAsync();
        await TestLowSpeedFailoverAsync();
        await TestResumeAndPartSafetyAsync();
        var perf = await PerformanceRegressionTests.RunAsync();
        _passed += perf.Passed;
        _failed += perf.Failed;
        Console.WriteLine($"\n==== 结果: {_passed} 通过, {_failed} 失败 ====");
        return _failed == 0 ? 0 : 1;
    }

    // ===================== 纯函数型测试 =====================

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
        Check(ch.Count == 12, $"Release 通道数 = 12（11 镜像 + 直连），实际 {ch.Count}");
        Check(ch.All(c => c.Name != "tvv.tw"), "不支持 Release 的镜像被排除");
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
        Check(clone.Count == 10, $"clone 通道数 = 10（9 镜像 + 直连），实际 {clone.Count}");
        Check(clone.All(c => c.Command != null && c.Command.StartsWith("git clone https://", StringComparison.Ordinal)), "clone 命令格式正确");
        Check(clone.Any(c => c.Url == "https://fastgit.cc/https://github.com/owner/repo.git"), "clone 前缀拼接正确");

        var zip = ChannelBuilder.ArchiveFromBranch("owner", "repo", "feature/x");
        Check(zip.Kind == TargetKind.Archive && zip.OriginalUrl == "https://github.com/owner/repo/archive/refs/heads/feature/x.zip", "分支源码包 URL");
        var tagZip = ChannelBuilder.ArchiveFromTag("owner", "repo", "v1.0.0");
        Check(tagZip.OriginalUrl == "https://github.com/owner/repo/archive/refs/tags/v1.0.0.zip", "tag 源码包 URL");
    }

    private static void TestSettingsAndMigration()
    {
        Section("配置、清单默认值与旧版迁移");
        var s = SettingsService.CreateDefault();
        var json = JsonSerializer.Serialize(s, SettingsService.JsonOpts);
        var back = JsonSerializer.Deserialize<AppSettings>(json, SettingsService.JsonOpts);
        Check(back != null && back.Mirrors.Count == 12, "配置可往返序列化");
        Check(back!.Mirrors.First(m => m.Id == "gh-proxy-com").Api, "镜像能力字段保留");
        Check(json.Contains("\"prefix\": \"https://gh-proxy.com/\"", StringComparison.Ordinal), "camelCase JSON 字段");
        Check(DefaultMirrors.Create().Count == 12, "内置 12 个镜像");
        Check(s.ManifestVersion == DefaultMirrors.ManifestVersion, "默认清单版本正确");
        Check(s.UpdateUrl == DefaultMirrors.DefaultUpdateUrl, "默认更新地址使用仓库固定地址");
        Check(DefaultMirrors.DefaultUpdateUrl.StartsWith("https://raw.githubusercontent.com/ThinkCX/MirrorSpeed/", StringComparison.Ordinal), "默认地址不再指向匿名粘贴站");

        var old = new AppSettings
        {
            UpdateUrl = "https://dpaste.com/BHPWQN3HA.txt",
            ManifestVersion = 0,
            Mirrors = DefaultMirrors.Create(),
            History = new List<string> { "old-history" }
        };
        SettingsService.Normalize(old);
        Check(old.UpdateUrl == DefaultMirrors.DefaultUpdateUrl, "旧 dpaste 默认地址迁移到仓库地址");
        Check(old.ManifestVersion == DefaultMirrors.ManifestVersion, "旧配置补齐清单版本");
        Check(old.History.SequenceEqual(new[] { "old-history" }), "迁移不丢历史记录");

        var custom = new AppSettings
        {
            UpdateUrl = "https://example.test/my-mirrors.json",
            Mirrors = DefaultMirrors.Create()
        };
        SettingsService.Normalize(custom);
        Check(custom.UpdateUrl == "https://example.test/my-mirrors.json", "用户自定义更新地址保持不变");
    }

    private static void TestDigestFormatting()
    {
        Section("SHA-256 规范化");
        string hex = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        Check(Formats.NormalizeSha256("sha256:" + hex) == hex, "接受 sha256: 前缀");
        Check(Formats.NormalizeSha256(hex.ToUpperInvariant()) == hex, "接受大写十六进制并归一化小写");
        Check(Formats.NormalizeSha256("sha512:" + hex) == null, "拒绝错误算法前缀");
        Check(Formats.NormalizeSha256("abc") == null, "拒绝短摘要");
        var asset = new ReleaseAsset { Digest = "sha256:" + hex };
        Check(asset.Sha256 == hex, "ReleaseAsset.digest 映射正确");
    }

    private static void TestGitHubAccess()
    {
        Section("GitHub 访问加速（标题识别 / DoH / hosts 区块）");

        Check(GitHubProjectTitleParser.TryParse("GitHub - ThinkCX/MirrorSpeed: GitHub 链接加速下载助手") is { Owner: "ThinkCX", Repo: "MirrorSpeed" }, "仓库标题（GitHub - 前缀）");
        Check(GitHubProjectTitleParser.TryParse("ThinkCX/MirrorSpeed: GitHub 链接加速下载助手 · GitHub - Personal - Microsoft Edge") is { Owner: "ThinkCX", Repo: "MirrorSpeed" }, "仓库标题（Edge 后缀）");
        Check(GitHubProjectTitleParser.TryParse("Issues · ThinkCX/MirrorSpeed · GitHub") is { Owner: "ThinkCX", Repo: "MirrorSpeed" }, "Issues 页面标题");
        Check(GitHubProjectTitleParser.TryParse("Pull requests · owner/repo · GitHub - Google Chrome") is { Owner: "owner", Repo: "repo" }, "Pull requests 页面标题");
        Check(GitHubProjectTitleParser.TryParse("Some issue title · owner/repo") is { Owner: "owner", Repo: "repo" }, "Issue 详情页标题");
        Check(GitHubProjectTitleParser.TryParse("owner/repo · GitHub - Mozilla Firefox") is { Owner: "owner", Repo: "repo" }, "仓库标题（Firefox 后缀）");
        Check(GitHubProjectTitleParser.TryParse("Fix foo/bar bug · owner/repo · GitHub") is { Owner: "owner", Repo: "repo" }, "优先识别末尾仓库而不是 issue 标题中的斜杠");
        Check(GitHubProjectTitleParser.TryParse("GitHub · Build and ship software on a single, collaborative platform") == null, "非仓库页面不识别");
        Check(GitHubProjectTitleParser.TryParse("ThinkCX (ThinkCX) · GitHub") == null, "用户主页不识别");
        Check(GitHubProjectTitleParser.TryParse("Example Domain - Google Chrome") == null, "普通网页不识别");
        Check(GitHubProjectTitleParser.BuildRepositoryUrl("owner", "repo") == "https://github.com/owner/repo", "生成仓库链接");
        Check(GitHubProjectTitleParser.TryParse("GitHub - ThinkCX/MirrorSpeed: preview - 夸克") is { Owner: "ThinkCX", Repo: "MirrorSpeed" }, "仓库标题（夸克后缀）");
        Check(GitHubProjectTitleParser.TryParse("Issues · ThinkCX/MirrorSpeed - 夸克") is { Owner: "ThinkCX", Repo: "MirrorSpeed" }, "Issues 标题（夸克后缀）");
        Check(GitHubProjectTitleParser.TryParse("ThinkCX/MirrorSpeed: MirrorSpeed — GitHub 链接加速下载助手（WPF / .NET 9 · 样本吞吐探测 · SHA-256 校验 · MIT） - 夸克") is { Owner: "ThinkCX", Repo: "MirrorSpeed" }, "实际夸克 GitHub 页面标题");

        var project = GitHubProjectUrlParser.TryParseProject("https://github.com/ThinkCX/MirrorSpeed");
        Check(project is { Owner: "ThinkCX", Repo: "MirrorSpeed", Kind: TargetKind.Repo } &&
              project.OriginalUrl == "https://github.com/ThinkCX/MirrorSpeed", "从浏览器地址栏 URL 识别仓库");
        project = GitHubProjectUrlParser.TryParseProject("https://github.com/owner/repo/issues/12");
        Check(project is { Owner: "owner", Repo: "repo", Kind: TargetKind.WebPage } &&
              project.OriginalUrl == "https://github.com/owner/repo/issues/12", "从 URL 识别工程并保留具体页面链接");
        project = GitHubProjectUrlParser.TryParseProject("github.com/owner/repo");
        Check(project is { Owner: "owner", Repo: "repo" }, "接受不带协议的 github.com URL");
        project = GitHubProjectUrlParser.TryParseProject("看看这个 https://github.com/owner/repo/releases/download/v1.0/app.zip 下载");
        Check(project is { Owner: "owner", Repo: "repo", Kind: TargetKind.ReleaseAsset }, "从包含文字的剪贴板内容识别 GitHub 链接");
        project = GitHubProjectUrlParser.TryParseProject("https://example.com https://github.com/owner/repo");
        Check(project is { Owner: "owner", Repo: "repo" }, "跳过前面无关链接并找到 GitHub 链接");
        project = GitHubProjectUrlParser.TryParseProject("https://raw.githubusercontent.com/owner/repo/main/a.txt");
        Check(project is { Owner: "owner", Repo: "repo", Kind: TargetKind.Raw }, "从 raw URL 识别工程");
        Check(GitHubProjectUrlParser.TryParseProject("https://github.com/settings/profile") == null, "过滤 GitHub 设置页");
        Check(GitHubProjectUrlParser.TryParseProject("https://github.com/notifications") == null, "过滤 GitHub 通知页");
        Check(GitHubProjectUrlParser.TryParseProject("https://gist.github.com/octocat/6cad326836d38bd3a7ae") == null, "Gist 不作为当前工程");
        Check(GitHubProjectUrlParser.TryParseProject("https://example.com/foo/bar") == null, "非 GitHub 链接不识别");

        var doh = GitHubAddressResolver.ParseDohJson("{\"Status\":0,\"Answer\":[{\"name\":\"github.com\",\"type\":1,\"data\":\"20.205.243.166\"},{\"name\":\"github.com\",\"type\":5,\"data\":\"alias\"},{\"name\":\"github.com\",\"type\":1,\"data\":\"127.0.0.1\"}]}");
        Check(doh.Count == 1 && doh[0] == "20.205.243.166", "DoH 解析 A 记录并过滤回环地址");
        Check(GitHubAddressResolver.ParseDohJson("{\"Status\":2,\"Answer\":[]}").Count == 0, "DoH 非零状态返回空");
        Check(GitHubAddressResolver.IsPublicIPv4(IPAddress.Parse("20.205.243.166")), "接受公网 IPv4");
        Check(!GitHubAddressResolver.IsPublicIPv4(IPAddress.Parse("127.0.0.1")), "过滤回环 IPv4");
        Check(!GitHubAddressResolver.IsPublicIPv4(IPAddress.Parse("10.0.0.1")), "过滤内网 IPv4");
        Check(!GitHubAddressResolver.IsPublicIPv4(IPAddress.Parse("192.168.1.2")), "过滤 C 类内网 IPv4");

        var m1 = new GitHubAccessMapping { Domain = "github.com", Ip = "20.205.243.166", LatencyMs = 123 };
        var m2 = new GitHubAccessMapping { Domain = "raw.githubusercontent.com", Ip = "185.199.108.133", LatencyMs = 88 };
        var appliedAt = new DateTimeOffset(2026, 12, 27, 22, 0, 0, TimeSpan.FromHours(8));
        var block = HostsBlockService.BuildBlock(new[] { m1, m2 }, appliedAt);
        Check(block.Contains(HostsBlockService.StartMarker) && block.Contains(HostsBlockService.EndMarker), "区块包含起止标记");
        Check(HostsBlockService.IsValidManagedBlock(block, out var parsedBlock) && parsedBlock.Count == 2, "区块格式有效");
        Check(HostsBlockService.BuildBlock(new[] { m1 }, appliedAt).Contains("github.com"), "区块包含域名映射");

        var original = "# sample hosts\r\n127.0.0.1 localhost\r\n";
        var applied = HostsBlockService.Apply(original, block);
        Check(applied.StartsWith(HostsBlockService.StartMarker, StringComparison.Ordinal), "区块放在 hosts 顶部");
        Check(applied.Contains("127.0.0.1 localhost", StringComparison.Ordinal), "原有 hosts 内容保留");
        Check(HostsBlockService.ContainsBlock(applied), "能检测到区块");
        Check(HostsBlockService.TryParseMappings(applied, out var parsed, out var updatedAt), "能读回映射");
        Check(parsed.Count == 2 && parsed.Any(x => x.Domain == "github.com" && x.Ip == "20.205.243.166"), "映射内容正确");
        Check(updatedAt == appliedAt, "更新时间读回");
        var again = HostsBlockService.Apply(applied, block);
        Check(again.Split(new[] { HostsBlockService.StartMarker }, StringSplitOptions.None).Length - 1 == 1, "重复应用不会叠加区块");
        var removed = HostsBlockService.Remove(applied);
        Check(removed == original, "移除后恢复原 hosts 内容");
        Check(!HostsBlockService.ContainsBlock(removed), "移除后无区块标记");
        Check(HostsBlockService.Remove(original) == original, "无区块时移除保持原样");

        var withBom = "\uFEFF" + original;
        var appliedBom = HostsBlockService.Apply(withBom, block);
        Check(appliedBom.StartsWith("\uFEFF", StringComparison.Ordinal), "保留 BOM");
        Check(HostsBlockService.Remove(appliedBom) == withBom, "BOM hosts 可完整恢复");

        var conflictHosts = "127.0.0.1 localhost\r\n20.205.243.166 github.com # other\r\n";
        Check(HostsBlockService.FindOtherEntries(conflictHosts, GitHubAccessDomains.All).SequenceEqual(new[] { "github.com" }), "检测到其他 GitHub hosts 条目");
        Check(!HostsBlockService.FindOtherEntries(applied, GitHubAccessDomains.All).Any(), "不把托管区块算作冲突");
        Check(!HostsBlockService.IsValidManagedBlock(block.Replace("github.com", "example.com"), out _), "拒绝非 GitHub 域名");
        Check(!HostsBlockService.IsValidManagedBlock(block.Replace("20.205.243.166", "127.0.0.1"), out _), "拒绝回环地址");
        Check(!HostsBlockService.IsValidManagedBlock(block + "\r\nextra", out _), "拒绝区块外多余内容");
        try
        {
            HostsBlockService.Apply(original, block.Replace(HostsBlockService.EndMarker, ""));
            Check(false, "拒绝不完整区块");
        }
        catch (ArgumentException)
        {
            Check(true, "拒绝不完整区块");
        }

        var tempDir = NewTempDir();
        try
        {
            var hostsPath = Path.Combine(tempDir, "hosts");
            File.WriteAllText(hostsPath, original, Encoding.Latin1);
            var text = HostsFileService.ReadText(hostsPath);
            Check(text == original, "hosts 文件按字节保持读取");
            HostsFileService.WriteText(hostsPath, HostsBlockService.Apply(text, block));
            Check(HostsBlockService.ContainsBlock(HostsFileService.ReadText(hostsPath)), "HostsFileService 写入后再读取成功");
            HostsFileService.WriteText(hostsPath, HostsBlockService.Remove(HostsFileService.ReadText(hostsPath)));
            Check(HostsFileService.ReadText(hostsPath) == original, "HostsFileService 恢复原内容");
        }
        finally
        {
            TryDeleteDir(tempDir);
        }

        var opsDir = NewTempDir();
        try
        {
            var opsHosts = Path.Combine(opsDir, "hosts");
            var blockPath = Path.Combine(opsDir, "block.txt");
            var backupPath = Path.Combine(opsDir, "hosts.backup");
            File.WriteAllText(opsHosts, original, Encoding.Latin1);
            File.WriteAllText(blockPath, block, new UTF8Encoding(false));
            HostsOperations.Apply(opsHosts, blockPath, backupPath);
            Check(File.Exists(backupPath) && HostsFileService.ReadText(backupPath) == original, "首次应用保存原始 hosts 备份");
            Check(HostsBlockService.ContainsBlock(HostsFileService.ReadText(opsHosts)), "HostsOperations 应用区块");

            var m3 = new GitHubAccessMapping { Domain = "github.com", Ip = "140.82.114.4", LatencyMs = 99 };
            var block2 = HostsBlockService.BuildBlock(new[] { m3 }, appliedAt.AddMinutes(1));
            File.WriteAllText(blockPath, block2, new UTF8Encoding(false));
            HostsOperations.Apply(opsHosts, blockPath, backupPath);
            var opsApplied = HostsFileService.ReadText(opsHosts);
            Check(opsApplied.Contains("140.82.114.4 github.com", StringComparison.Ordinal), "HostsOperations 可更新区块内容");
            Check(opsApplied.Split(new[] { HostsBlockService.StartMarker }, StringSplitOptions.None).Length - 1 == 1, "HostsOperations 更新不叠加区块");
            Check(HostsFileService.ReadText(backupPath) == original, "后续应用不覆盖原始 hosts 备份");

            HostsOperations.Remove(opsHosts);
            Check(HostsFileService.ReadText(opsHosts) == original, "HostsOperations 恢复原始 hosts");
            HostsOperations.Remove(opsHosts);
            Check(HostsFileService.ReadText(opsHosts) == original, "重复恢复保持 hosts 原样");

            File.WriteAllText(blockPath, "not a managed block", new UTF8Encoding(false));
            try
            {
                HostsOperations.Apply(opsHosts, blockPath, backupPath);
                Check(false, "HostsOperations 拒绝无效区块文件");
            }
            catch (InvalidDataException)
            {
                Check(HostsFileService.ReadText(opsHosts) == original, "拒绝无效区块且不改动 hosts");
            }
        }
        finally
        {
            TryDeleteDir(opsDir);
        }

        var s = SettingsService.CreateDefault();
        var json = JsonSerializer.Serialize(s, SettingsService.JsonOpts);
        var back = JsonSerializer.Deserialize<AppSettings>(json, SettingsService.JsonOpts);
        Check(back?.AutoCopyVisitedRepoLink == true, "自动复制工程链接默认开启");
    }

    // ===================== 本地 mock 网络测试 =====================

    private static async Task TestProbeAsync()
    {
        Section("真实吞吐探测（mock HTTP）");
        byte[] data = MakeData(300 * 1024, 1);
        await using var server = new MockHttpServer(_ => new MockResponse
        {
            Body = data,
            ETag = "\"v1\"",
            DelayPerChunkMs = 1
        });
        using var probe = new ChannelProbeService();

        var r = await probe.CheckAsync(server.BaseUrl + "/asset.bin");
        Check(r.Ok, "样本探测成功");
        Check(r.StatusCode == 206, "Range 样本返回 206");
        Check(r.SupportsRange, "记录支持 Range");
        Check(r.TotalBytes == data.Length, "从 Content-Range 记录总大小");
        Check(r.ETag == "\"v1\"", "记录 ETag");
        Check(r.BytesRead == ChannelProbeService.DefaultSampleBytes, "只读取 256KB 样本");
        Check(r.BytesPerSecond > 0, "记录正数吞吐");
        Check(r.TtfbMs >= 1, "记录首字节耗时");

        await using var htmlServer = new MockHttpServer(_ => new MockResponse
        {
            Body = Encoding.UTF8.GetBytes("<html><body>blocked</body></html>"),
            ContentType = "text/html; charset=utf-8"
        });
        var html = await probe.CheckAsync(htmlServer.BaseUrl + "/not-a-real-file.bin");
        Check(!html.Ok && html.FailureKind == ProbeFailureKind.Html, "HTML 错误页判为不可用");

        await using var noRangeServer = new MockHttpServer(_ => new MockResponse
        {
            Body = data,
            SupportsRange = false,
            ETag = "\"v1\""
        });
        var noRange = await probe.CheckAsync(noRangeServer.BaseUrl + "/asset.bin");
        Check(noRange.Ok && !noRange.SupportsRange, "服务器忽略 Range 时仍可用并标记单流");
        Check(noRange.BytesRead == ChannelProbeService.DefaultSampleBytes, "忽略 Range 时仍只读 256KB 样本");

        await using var slowServer = new MockHttpServer(_ => new MockResponse
        {
            Body = data,
            WriteChunkBytes = 4096,
            DelayPerChunkMs = 120
        });
        var sw = Stopwatch.StartNew();
        var slow = await probe.CheckAsync(slowServer.BaseUrl + "/slow.bin");
        sw.Stop();
        Check(slow.Ok && slow.BytesRead > 0 && slow.BytesRead < data.Length, "慢通道超时后保留已读样本并给出吞吐下界");
        Check(sw.Elapsed < TimeSpan.FromSeconds(5), "慢通道探测不会无限等待");
    }

    private static async Task TestMirrorUpdatesAsync()
    {
        Section("镜像清单更新与能力逐项验证（mock HTTP）");
        MockHttpServer? serverRef = null;
        await using var server = new MockHttpServer(req =>
        {
            if (req.Target.StartsWith("/manifest.json", StringComparison.Ordinal))
            {
                return MockResponse.Json(new
                {
                    version = 3,
                    mirrors = new[]
                    {
                        new
                        {
                            name = "mock-mirror",
                            prefix = serverRef!.BaseUrl + "/m/",
                            release = true,
                            raw = true,
                            api = true
                        }
                    }
                });
            }

            if (req.Target.Contains("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
                return MockResponse.Text("mock raw body");
            return MockResponse.Status(404);
        });
        serverRef = server;

        using var probe = new ChannelProbeService();
        var updater = new MirrorUpdateService(probe);
        var settings = new AppSettings
        {
            ManifestVersion = 2,
            Mirrors = new List<MirrorConfig>(),
            History = new List<string>()
        };
        var result = await updater.UpdateAsync(settings, server.BaseUrl + "/manifest.json");
        Check(result.Success && result.Added == 1, "新镜像通过已验证的 Raw 能力加入");
        var added = settings.Mirrors.Single();
        Check(added.Raw, "Raw 能力被保留");
        Check(!added.Release && !added.Api, "未通过逐项验证的 Release/API 能力被关闭");
        Check(settings.ManifestVersion == 3, "清单版本向前更新");
        Check(settings.Mirrors.All(m => m.NormalizedPrefix.StartsWith(server.BaseUrl, StringComparison.Ordinal)), "清单未经过其他公共镜像中转");

        var rollbackSettings = new AppSettings
        {
            ManifestVersion = 9,
            Mirrors = new List<MirrorConfig>(),
            History = new List<string>()
        };
        var rollback = await updater.UpdateAsync(rollbackSettings, server.BaseUrl + "/manifest.json");
        Check(!rollback.Success && rollback.Message.Contains("过旧", StringComparison.Ordinal), "拒绝版本回滚");
    }

    private static async Task TestSingleStreamAndIntegrityAsync()
    {
        Section("单流下载、SHA-256 与失败换源（mock HTTP）");
        string tmp = NewTempDir();
        try
        {
            byte[] good = MakeData(200 * 1024, 2);
            byte[] bad = (byte[])good.Clone();
            bad[0] ^= 0xFF;
            string digest = Sha(good);

            await using var goodServer = new MockHttpServer(_ => new MockResponse { Body = good, ETag = "\"good\"" });
            await using var badServer = new MockHttpServer(_ => new MockResponse { Body = bad, ETag = "\"bad\"" });
            var manager = NewManager(tmp);

            var verified = manager.Enqueue("verified.bin",
                new[] { new DownloadCandidate("good", goodServer.BaseUrl + "/a.bin") }, good.Length, digest);
            Check(await WaitTerminalAsync(verified, 15), "官方摘要下载在限时内完成");
            Check(verified.Status == DownloadStatus.Completed && verified.VerificationState == VerificationState.Verified, "官方摘要正确时显示已验证");
            Check(File.ReadAllBytes(verified.SavePath).SequenceEqual(good), "校验通过的内容正确");
            Check(verified.ActualSha256 == digest, "保存实际 SHA-256");
            Check(!File.Exists(verified.PartPath), "完成后无 .part 残留");

            var unverified = manager.Enqueue("unverified.bin",
                new[] { new DownloadCandidate("good", goodServer.BaseUrl + "/a.bin") }, good.Length, null);
            Check(await WaitTerminalAsync(unverified, 15), "无摘要下载在限时内完成");
            Check(unverified.Status == DownloadStatus.Completed && unverified.VerificationState == VerificationState.Unverified, "没有官方摘要时标记未验证");
            Check(unverified.ActualSha256 == digest, "未验证任务仍记录实际哈希");

            var tampered = manager.Enqueue("tampered.bin",
                new[] { new DownloadCandidate("bad", badServer.BaseUrl + "/a.bin") }, good.Length, digest);
            Check(await WaitTerminalAsync(tampered, 15), "同长度篡改下载在限时内结束");
            Check(tampered.Status == DownloadStatus.Failed && tampered.VerificationState == VerificationState.Failed, "同长度篡改写 SHA-256 失败");
            Check(!File.Exists(tampered.SavePath), "校验失败不产出正式文件");
            Check(!File.Exists(tampered.PartPath), "校验失败不保留坏数据用于续传");

            var fallback = manager.Enqueue("fallback.bin",
                new[]
                {
                    new DownloadCandidate("bad", badServer.BaseUrl + "/a.bin"),
                    new DownloadCandidate("good", goodServer.BaseUrl + "/a.bin")
                }, good.Length, digest);
            Check(await WaitTerminalAsync(fallback, 15), "校验失败后换源下载完成");
            Check(fallback.Status == DownloadStatus.Completed && fallback.VerificationState == VerificationState.Verified, "换源后恢复已验证");
            Check(fallback.CurrentChannel == "good" && File.ReadAllBytes(fallback.SavePath).SequenceEqual(good), "换源从零重下且内容正确");
        }
        finally
        {
            TryDeleteDir(tmp);
        }
    }

    private static async Task TestSegmentedDownloadsAsync()
    {
        Section("分段并发下载与版本一致性（mock HTTP）");
        string tmp = NewTempDir();
        try
        {
            byte[] content = MakeData(512 * 1024, 3);
            string digest = Sha(content);
            var options = SmallSegmentOptions(4);
            var manager = NewManager(tmp, options);

            // 1) 单镜像 4 段并发
            await using var server = new MockHttpServer(_ => new MockResponse
            {
                Body = content,
                ETag = "\"seg-v1\"",
                DelayPerChunkMs = 25,
                WriteChunkBytes = 16 * 1024
            });
            string url = server.BaseUrl + "/seg.bin";
            var segmented = manager.Enqueue("segmented.bin",
                new[] { SegmentCandidate("mirror", url, "\"seg-v1\"", content.Length) },
                content.Length, digest);
            Check(await WaitTerminalAsync(segmented, 20), "分段下载在限时内完成");
            Check(segmented.Status == DownloadStatus.Completed && segmented.VerificationState == VerificationState.Verified, "分段下载完成后已验证");
            Check(File.ReadAllBytes(segmented.SavePath).SequenceEqual(content), "分段合并内容正确");
            Check(!Directory.Exists(segmented.PartsPath) && !File.Exists(segmented.PartPath), "分段完成后清理临时分片");
            Check(server.MaxConcurrentHandlers >= 2, $"确实发生并发分段请求（最大并发 {server.MaxConcurrentHandlers}）");

            // 2) 相同强 ETag 的两个镜像允许分担分段
            await using var multiA = new MockHttpServer(_ => new MockResponse
            {
                Body = content, ETag = "\"multi-v1\"", DelayPerChunkMs = 25
            });
            await using var multiB = new MockHttpServer(_ => new MockResponse
            {
                Body = content, ETag = "\"multi-v1\"", DelayPerChunkMs = 25
            });
            var multi = manager.Enqueue("multi.bin",
                new[]
                {
                    SegmentCandidate("A", multiA.BaseUrl + "/multi.bin", "\"multi-v1\"", content.Length),
                    SegmentCandidate("B", multiB.BaseUrl + "/multi.bin", "\"multi-v1\"", content.Length)
                }, content.Length, digest);
            Check(await WaitTerminalAsync(multi, 20), "同 ETag 双镜像分段完成");
            Check(multi.Status == DownloadStatus.Completed && multi.VerificationState == VerificationState.Verified, "双镜像分段结果已验证");
            Check(multiA.RequestCount > 0 && multiB.RequestCount > 0, "同版本双镜像均参与分段");
            Check(File.ReadAllBytes(multi.SavePath).SequenceEqual(content), "双镜像分段内容正确");

            // 3) 不同 ETag 的镜像不得参与拼片
            await using var singleA = new MockHttpServer(_ => new MockResponse
            {
                Body = content, ETag = "\"only-a\"", DelayPerChunkMs = 25
            });
            await using var otherB = new MockHttpServer(_ => new MockResponse
            {
                Body = content, ETag = "\"other-version\"", DelayPerChunkMs = 25
            });
            var isolated = manager.Enqueue("isolated.bin",
                new[]
                {
                    SegmentCandidate("A", singleA.BaseUrl + "/isolated.bin", "\"only-a\"", content.Length),
                    SegmentCandidate("B", otherB.BaseUrl + "/isolated.bin", "\"other-version\"", content.Length)
                }, content.Length, digest);
            Check(await WaitTerminalAsync(isolated, 20), "不同 ETag 场景下仍可完成");
            Check(isolated.Status == DownloadStatus.Completed && isolated.VerificationState == VerificationState.Verified, "不同 ETag 场景结果已验证");
            Check(otherB.RequestCount == 0, "不同 ETag 的镜像不参与分段");

            // 4) 分段请求被忽略 Range 时回退单流
            await using var noRange = new MockHttpServer(_ => new MockResponse
            {
                Body = content, ETag = "\"no-range\"", SupportsRange = false, DelayPerChunkMs = 1
            });
            var fallback = manager.Enqueue("range-fallback.bin",
                new[] { SegmentCandidate("no-range", noRange.BaseUrl + "/fallback.bin", "\"no-range\"", content.Length) },
                content.Length, digest);
            Check(await WaitTerminalAsync(fallback, 20), "Range 被忽略时回退单流并完成");
            Check(fallback.Status == DownloadStatus.Completed && fallback.VerificationState == VerificationState.Verified, "单流回退结果已验证");
            Check(File.ReadAllBytes(fallback.SavePath).SequenceEqual(content), "单流回退内容完整且未重复拼接");
            Check(!Directory.Exists(fallback.PartsPath), "单流回退清理临时分片");

            // 5) 分段完成后摘要错误仍要丢弃
            await using var badContentServer = new MockHttpServer(_ => new MockResponse
            {
                Body = badBytes(content), ETag = "\"seg-bad\""
            });
            var badSeg = manager.Enqueue("bad-seg.bin",
                new[] { SegmentCandidate("bad", badContentServer.BaseUrl + "/bad.bin", "\"seg-bad\"", content.Length) },
                content.Length, digest);
            Check(await WaitTerminalAsync(badSeg, 20), "分段摘要失败的下载在限时内结束");
            Check(badSeg.Status == DownloadStatus.Failed && badSeg.VerificationState == VerificationState.Failed, "分段摘要失败标记为失败");
            Check(!File.Exists(badSeg.SavePath) && !Directory.Exists(badSeg.PartsPath), "分段摘要失败后不保留正式文件或分片");
        }
        finally
        {
            TryDeleteDir(tmp);
        }
    }

    private static async Task TestSegmentedResumeAsync()
    {
        Section("分段暂停续传（mock HTTP）");
        string tmp = NewTempDir();
        try
        {
            byte[] content = MakeData(1024 * 1024, 7);
            await using var server = new MockHttpServer(_ => new MockResponse
            {
                Body = content,
                ETag = "\"seg-resume\"",
                DelayPerChunkMs = 60
            });
            var manager = NewManager(tmp, SmallSegmentOptions(2));
            var task = manager.Enqueue("seg-resume.bin", new[]
            {
                SegmentCandidate("mirror", server.BaseUrl + "/resume.bin", "\"seg-resume\"", content.Length)
            }, content.Length, Sha(content));

            bool partial = false;
            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < deadline)
            {
                if (task.Status == DownloadStatus.Downloading && task.BytesReceived >= 350 * 1024)
                {
                    partial = true;
                    break;
                }
                await Task.Delay(10);
            }
            Check(partial, "分段下载在取消前已推进多个分片");
            manager.Cancel(task);
            Check(await WaitCanceledAsync(task, 5), "分段取消后状态为已暂停");

            var completedStarts = new HashSet<long>();
            if (Directory.Exists(task.PartsPath))
            {
                foreach (var file in Directory.EnumerateFiles(task.PartsPath, "chunk-*.bin"))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (new FileInfo(file).Length == 128 * 1024 &&
                        int.TryParse(name.AsSpan("chunk-".Length), out int index))
                    {
                        completedStarts.Add(index * 128L * 1024);
                    }
                }
            }
            Check(completedStarts.Count > 0, "取消后保留已完成分片与状态");

            int before = server.Requests.Count;
            manager.Resume(task);
            bool done = await WaitTerminalAsync(task, 25);
            Check(done && task.Status == DownloadStatus.Completed && task.VerificationState == VerificationState.Verified,
                "分段暂停后继续并校验通过");
            var resumedRanges = server.Requests.Skip(before)
                .Where(r => r.RangeFrom.HasValue)
                .Select(r => r.RangeFrom!.Value)
                .ToList();
            Check(completedStarts.All(start => !resumedRanges.Contains(start)), "续传不会重下已完成分片");
            Check(File.ReadAllBytes(task.SavePath).SequenceEqual(content), "分段续传后内容完整");
            Check(!Directory.Exists(task.PartsPath) && !File.Exists(task.PartPath), "分段续传完成清理临时文件");
        }
        finally
        {
            TryDeleteDir(tmp);
        }
    }

    private static async Task TestRetryAfterAsync()
    {
        Section("429 / Retry-After 重试（mock HTTP）");
        string tmp = NewTempDir();
        try
        {
            byte[] content = MakeData(128 * 1024, 4);
            int calls = 0;
            await using var server = new MockHttpServer(_ =>
            {
                int call = Interlocked.Increment(ref calls);
                return call == 1
                    ? MockResponse.Status(429, "1")
                    : new MockResponse { Body = content };
            });
            var options = new DownloadOptions
            {
                MaxTransientRetries = 1,
                MaxRetryAfter = TimeSpan.FromSeconds(2),
                RetryJitterMilliseconds = 0
            };
            var manager = NewManager(tmp, options);
            var sw = Stopwatch.StartNew();
            var task = manager.Enqueue("retry-after.bin",
                new[] { new DownloadCandidate("rate-limited", server.BaseUrl + "/file.bin") }, content.Length, Sha(content));
            bool done = await WaitTerminalAsync(task, 10);
            sw.Stop();
            Check(done && task.Status == DownloadStatus.Completed && task.VerificationState == VerificationState.Verified, "429 后按 Retry-After 重试成功");
            Check(server.RequestCount == 2, "429 后只重试一次并成功");
            Check(sw.Elapsed >= TimeSpan.FromMilliseconds(800), $"实际等待了 Retry-After（{sw.Elapsed.TotalMilliseconds:0} ms）");
            Check(File.ReadAllBytes(task.SavePath).SequenceEqual(content), "重试后的文件内容正确");
        }
        finally
        {
            TryDeleteDir(tmp);
        }
    }

    private static async Task TestLowSpeedFailoverAsync()
    {
        Section("持续低速切换（mock HTTP）");
        string tmp = NewTempDir();
        try
        {
            byte[] content = MakeData(512 * 1024, 5);
            await using var slowServer = new MockHttpServer(_ => new MockResponse
            {
                Body = content,
                WriteChunkBytes = 4096,
                DelayPerChunkMs = 100
            });
            await using var fastServer = new MockHttpServer(_ => new MockResponse { Body = content });
            var options = new DownloadOptions
            {
                SegmentConnections = 1,
                LowSpeedWarmup = TimeSpan.FromMilliseconds(100),
                LowSpeedWindow = TimeSpan.FromMilliseconds(400),
                MaxTransientRetries = 0
            };
            var manager = NewManager(tmp, options);
            var task = manager.Enqueue("slow-to-fast.bin", new[]
            {
                new DownloadCandidate("slow", slowServer.BaseUrl + "/slow.bin", ThroughputBps: 1_000_000),
                new DownloadCandidate("fast", fastServer.BaseUrl + "/fast.bin", ThroughputBps: 1_000_000)
            }, content.Length, Sha(content));
            bool done = await WaitTerminalAsync(task, 20);
            Check(done && task.Status == DownloadStatus.Completed && task.VerificationState == VerificationState.Verified, "持续低速会切换通道并完成");
            Check(task.CurrentChannel == "fast" && fastServer.RequestCount > 0, "低速通道确实被替换");
            Check(File.ReadAllBytes(task.SavePath).SequenceEqual(content), "低速切换后的内容正确");
        }
        finally
        {
            TryDeleteDir(tmp);
        }
    }

    private static async Task TestResumeAndPartSafetyAsync()
    {
        Section("暂停续传与跨源 .part 安全（mock HTTP）");
        string tmp = NewTempDir();
        try
        {
            byte[] content = MakeData(1024 * 1024, 6);
            await using var server = new MockHttpServer(_ => new MockResponse
            {
                Body = content,
                ETag = "\"resume-v1\"",
                SupportsRange = true,
                WriteChunkBytes = 16 * 1024,
                DelayPerChunkMs = 30
            });
            var options = new DownloadOptions { SegmentConnections = 1 };
            var manager = NewManager(tmp, options);
            var task = manager.Enqueue("resume.bin", new[]
            {
                new DownloadCandidate("mirror", server.BaseUrl + "/resume.bin", 0, true, content.Length, "\"resume-v1\"")
            }, content.Length, Sha(content));

            bool started = false;
            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < deadline)
            {
                if (task.Status == DownloadStatus.Downloading && task.BytesReceived >= 64 * 1024)
                {
                    started = true;
                    break;
                }
                await Task.Delay(10);
            }
            Check(started, "下载在取消前已写入部分数据");
            manager.Cancel(task);
            Check(await WaitCanceledAsync(task, 5), "取消后状态为已暂停");
            Check(File.Exists(task.PartPath) && new FileInfo(task.PartPath).Length > 0, "暂停保留 .part 断点");
            long partLength = File.Exists(task.PartPath) ? new FileInfo(task.PartPath).Length : 0;
            manager.Resume(task);
            bool done = await WaitTerminalAsync(task, 20);
            Check(done && task.Status == DownloadStatus.Completed && task.VerificationState == VerificationState.Verified, "同源暂停后续传并校验通过");
            Check(partLength < content.Length, "续传没有从头重下");
            Check(File.ReadAllBytes(task.SavePath).SequenceEqual(content), "续传后内容完整");
            Check(!File.Exists(task.PartPath), "续传完成后无 .part 残留");

            // 不同来源、不同 ETag：不能复用失败源留下的 .part
            byte[] wrong = badBytes(content);
            await using var interrupted = new MockHttpServer(_ => new MockResponse
            {
                Body = wrong,
                ETag = "\"different-source\"",
                SupportsRange = true,
                TruncateAfterBytes = 128 * 1024
            });
            await using var goodServer = new MockHttpServer(_ => new MockResponse
            {
                Body = content,
                ETag = "\"good-source\"",
                SupportsRange = true
            });
            var safeTask = manager.Enqueue("cross-source.bin", new[]
            {
                new DownloadCandidate("interrupted", interrupted.BaseUrl + "/a.bin", 0, true, content.Length, "\"different-source\""),
                new DownloadCandidate("good", goodServer.BaseUrl + "/a.bin", 0, true, content.Length, "\"good-source\"")
            }, content.Length, Sha(content));
            bool safeDone = await WaitTerminalAsync(safeTask, 20);
            Check(safeDone && safeTask.Status == DownloadStatus.Completed && safeTask.VerificationState == VerificationState.Verified, "失败源断点不会污染换源结果");
            Check(safeTask.CurrentChannel == "good" && File.ReadAllBytes(safeTask.SavePath).SequenceEqual(content), "跨源换源从零重下正确内容");
        }
        finally
        {
            TryDeleteDir(tmp);
        }
    }

    // ===================== 测试辅助 =====================

    private static DownloadManager NewManager(string dir, DownloadOptions? options = null)
    {
        var settings = new AppSettings
        {
            DownloadDir = dir,
            AutoFallback = true,
            Mirrors = new List<MirrorConfig>()
        };
        return new DownloadManager(() => settings, options);
    }

    private static DownloadOptions SmallSegmentOptions(int connections) => new()
    {
        SegmentThresholdBytes = 256 * 1024,
        SegmentConnections = connections,
        MinSegmentChunkBytes = 64 * 1024,
        MaxSegmentChunkBytes = 128 * 1024,
        LowSpeedWarmup = TimeSpan.FromSeconds(5),
        LowSpeedWindow = TimeSpan.FromSeconds(5)
    };

    private static DownloadCandidate SegmentCandidate(string name, string url, string etag, long total) =>
        new(name, url, ThroughputBps: 1_000_000, SupportsRange: true, TotalBytes: total, ETag: etag);

    private static byte[] MakeData(int length, int seed)
    {
        byte[] data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static byte[] badBytes(byte[] source)
    {
        byte[] copy = (byte[])source.Clone();
        copy[^1] ^= 0xFF;
        return copy;
    }

    private static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MirrorSpeedTests_" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { /* 测试临时目录清理失败不影响断言结果 */ }
    }

    private static async Task<bool> WaitTerminalAsync(DownloadTask task, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (task.Status is DownloadStatus.Completed or DownloadStatus.Failed) return true;
            await Task.Delay(25);
        }
        return false;
    }

    private static async Task<bool> WaitCanceledAsync(DownloadTask task, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (task.Status == DownloadStatus.Canceled) return true;
            await Task.Delay(25);
        }
        return false;
    }
}
