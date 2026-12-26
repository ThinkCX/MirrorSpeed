namespace MirrorSpeed.Models;

/// <summary>下载引擎参数；主程序使用默认值，测试可缩短等待窗口与分段阈值。</summary>
public sealed class DownloadOptions
{
    public int MaxConcurrentTasks { get; init; } = 2;
    public int SegmentConnections { get; init; } = 8;
    public long SegmentThresholdBytes { get; init; } = 8L * 1024 * 1024;
    public long MinSegmentChunkBytes { get; init; } = 1L * 1024 * 1024;
    public long MaxSegmentChunkBytes { get; init; } = 4L * 1024 * 1024;
    public TimeSpan LowSpeedWarmup { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan LowSpeedWindow { get; init; } = TimeSpan.FromSeconds(10);
    public int MaxTransientRetries { get; init; } = 2;
    public int SegmentChunkAttempts { get; init; } = 2;
    public TimeSpan MaxRetryAfter { get; init; } = TimeSpan.FromSeconds(15);
    public int RetryJitterMilliseconds { get; init; } = 200;
}
