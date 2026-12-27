using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MirrorSpeed.Services;

/// <summary>读写系统 hosts（保持字节不变地处理非 ASCII 注释），并尝试刷新 DNS 缓存。</summary>
public static class HostsFileService
{
    public static string ReadText(string path) => File.ReadAllText(path, Encoding.Latin1);

    public static void WriteText(string path, string text)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var temp = path + ".mirrorspeed.tmp";
        File.WriteAllText(temp, text, Encoding.Latin1);
        try
        {
            if (File.Exists(path))
            {
                // Replace 保留目标文件的 ACL；若宿主文件正被占用则抛出异常，由上层提示。
                File.Replace(temp, path, null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temp, path);
            }
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
    }

    public static void FlushDnsCache()
    {
        try { DnsFlushResolverCache(); } catch { }
    }

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern bool DnsFlushResolverCache();
}
