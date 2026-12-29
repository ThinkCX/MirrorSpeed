using System.IO;
using System.Text;
using System.Text.Json;
using MirrorSpeed.Models;

namespace MirrorSpeed.Services;

public static class GitHubAccessStateStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static GitHubAccessState Load()
    {
        try
        {
            if (!File.Exists(AccessPaths.StatePath)) return new GitHubAccessState();
            var json = File.ReadAllText(AccessPaths.StatePath, Encoding.UTF8);
            var state = JsonSerializer.Deserialize<GitHubAccessState>(json, SettingsService.JsonOpts);
            if (state == null) return new GitHubAccessState();
            if (state.Mappings == null) state.Mappings = new List<GitHubAccessMapping>();
            return state;
        }
        catch
        {
            return new GitHubAccessState();
        }
    }

    public static void Save(GitHubAccessState state)
    {
        try
        {
            Directory.CreateDirectory(AccessPaths.DataDir);
            var json = JsonSerializer.Serialize(state, SettingsService.JsonOpts);
            File.WriteAllText(AccessPaths.StatePath, json, Utf8NoBom);
        }
        catch
        {
            // 状态文件仅用于展示与恢复提示，写入失败不影响 hosts 操作本身
        }
    }
}
