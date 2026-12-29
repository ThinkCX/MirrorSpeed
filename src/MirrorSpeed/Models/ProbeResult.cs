namespace MirrorSpeed.Models;

public enum ProbeFailureKind
{
    None,
    Http,
    Timeout,
    Network,
    InvalidResponse,
    Html
}

/// <summary>真实下载样本探测结果：首字节耗时、稳定吞吐、Range 能力与版本标识。</summary>
public sealed record ProbeResult(
    bool Ok,
    int StatusCode,
    long TtfbMs,
    double BytesPerSecond,
    long BytesRead,
    bool SupportsRange,
    long? TotalBytes,
    string? ContentType,
    string? ETag,
    string? Error,
    ProbeFailureKind FailureKind = ProbeFailureKind.None);
