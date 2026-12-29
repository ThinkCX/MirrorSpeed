using System.IO;
using System.Text;

namespace MirrorSpeed.Services;

/// <summary>hosts 应用/恢复的实际文件操作；与提权入口分开，便于使用临时目录验证。</summary>
public static class HostsOperations
{
    public static void Apply(string hostsPath, string blockFilePath, string backupPath)
    {
        var block = File.ReadAllText(blockFilePath, Encoding.UTF8);
        if (!HostsBlockService.IsValidManagedBlock(block, out _))
            throw new InvalidDataException("无效的 MirrorSpeed hosts 区块。");

        var hosts = HostsFileService.ReadText(hostsPath);
        if (!HostsBlockService.ContainsBlock(hosts))
        {
            var backupDir = Path.GetDirectoryName(backupPath);
            if (!string.IsNullOrEmpty(backupDir)) Directory.CreateDirectory(backupDir);
            File.Copy(hostsPath, backupPath, overwrite: true);
        }

        HostsFileService.WriteText(hostsPath, HostsBlockService.Apply(hosts, block));
        HostsFileService.FlushDnsCache();
    }

    public static void Remove(string hostsPath)
    {
        var hosts = HostsFileService.ReadText(hostsPath);
        if (!HostsBlockService.ContainsBlock(hosts)) return;
        HostsFileService.WriteText(hostsPath, HostsBlockService.Remove(hosts));
        HostsFileService.FlushDnsCache();
    }
}
