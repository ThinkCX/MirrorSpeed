namespace MirrorSpeed.Models;

/// <summary>一条可用于下载 / 克隆的通道。</summary>
public sealed record ChannelOption(
    string Name,
    string Url,
    string KindLabel,
    bool IsDirect,
    string? Command = null,
    string? Note = null);

/// <summary>下载候选。探测字段来自同一目标 URL 的真实吞吐探测，未探测时保持默认值。</summary>
public sealed record DownloadCandidate(
    string ChannelName,
    string Url,
    double ThroughputBps = 0,
    bool SupportsRange = false,
    long? TotalBytes = null,
    string? ETag = null);

public class DownloadException : Exception
{
    public DownloadException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class IntegrityException : DownloadException
{
    public IntegrityException(string message) : base(message) { }
}

public sealed class LowSpeedException : DownloadException
{
    public LowSpeedException(string message) : base(message) { }
}

public sealed class RangeNotSupportedException : DownloadException
{
    public RangeNotSupportedException(string message) : base(message) { }
}

public sealed class VersionMismatchException : DownloadException
{
    public VersionMismatchException(string message) : base(message) { }
}
