using System.IO;

namespace MirrorSpeed.Services;

/// <summary>访问加速功能使用的本机路径。</summary>
public static class AccessPaths
{
    public static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MirrorSpeed", "access");

    public static string StatePath => Path.Combine(DataDir, "state.json");
    public static string BlockPath => Path.Combine(DataDir, "hosts-block.txt");
    public static string BackupPath => Path.Combine(DataDir, "hosts.backup");
    public static string HelperErrorLog => Path.Combine(DataDir, "helper-error.log");

    public static string HostsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
}
