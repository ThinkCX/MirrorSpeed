using System.IO;
using System.Text;

namespace MirrorSpeed.Services;

/// <summary>
/// 以提权进程运行时执行 hosts 合并/移除。普通启动不会进入这里。
/// 支持的参数：--accel-apply "区块文件路径" / --accel-remove。
/// </summary>
public static class AccessHostsHelper
{
    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0 || (args[0] != "--accel-apply" && args[0] != "--accel-remove"))
            return false;

        try
        {
            if (args[0] == "--accel-apply")
            {
                if (args.Length != 2)
                {
                    exitCode = 2;
                    return true;
                }

                HostsOperations.Apply(AccessPaths.HostsPath, args[1], AccessPaths.BackupPath);
            }
            else
            {
                HostsOperations.Remove(AccessPaths.HostsPath);
            }

            exitCode = 0;
        }
        catch (InvalidDataException)
        {
            exitCode = 3;
        }
        catch (Exception ex)
        {
            exitCode = 4;
            try
            {
                Directory.CreateDirectory(AccessPaths.DataDir);
                File.AppendAllText(AccessPaths.HelperErrorLog,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n", Encoding.UTF8);
            }
            catch
            {
                // 帮助进程不能再向 UI 报错，由退出码告知父进程
            }
        }
        return true;
    }
}
