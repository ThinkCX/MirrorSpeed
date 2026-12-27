using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace MirrorSpeed.Services;

/// <summary>通过 UAC 提权的同名程序写入或移除 hosts 区块，并在之后复核结果。</summary>
public sealed class GitHubAccessElevationService
{
    public const int ElevationCancelledCode = -1223;
    public const int VerifyFailedCode = -1001;
    public const int VerifyStillPresentCode = -1002;

    public bool HasManagedBlock()
    {
        try
        {
            return HostsBlockService.ContainsBlock(HostsFileService.ReadText(AccessPaths.HostsPath));
        }
        catch
        {
            return false;
        }
    }

    public async Task<int> ApplyBlockAsync(string block, CancellationToken ct = default)
    {
        Directory.CreateDirectory(AccessPaths.DataDir);
        await File.WriteAllTextAsync(AccessPaths.BlockPath, block,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct).ConfigureAwait(false);

        var code = await RunElevatedAsync($"--accel-apply \"{AccessPaths.BlockPath}\"", ct)
            .ConfigureAwait(false);
        if (code != 0) return code;

        try
        {
            var hosts = HostsFileService.ReadText(AccessPaths.HostsPath);
            return HostsBlockService.ContainsBlock(hosts) ? 0 : VerifyFailedCode;
        }
        catch
        {
            return VerifyFailedCode;
        }
    }

    public async Task<int> RemoveBlockAsync(CancellationToken ct = default)
    {
        var code = await RunElevatedAsync("--accel-remove", ct).ConfigureAwait(false);
        if (code != 0) return code;

        try
        {
            var hosts = HostsFileService.ReadText(AccessPaths.HostsPath);
            return HostsBlockService.ContainsBlock(hosts) ? VerifyStillPresentCode : 0;
        }
        catch
        {
            return VerifyStillPresentCode;
        }
    }

    private static async Task<int> RunElevatedAsync(string arguments, CancellationToken ct)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
            throw new InvalidOperationException("无法确定 MirrorSpeed 程序路径。");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("无法启动提权进程。");
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return ElevationCancelledCode;
        }
    }
}
