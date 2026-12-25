namespace MirrorSpeed.Models;

/// <summary>一条可用于下载 / 克隆的通道。</summary>
public sealed record ChannelOption(
    string Name,
    string Url,
    string KindLabel,
    bool IsDirect,
    string? Command = null,
    string? Note = null);

public sealed record DownloadCandidate(string ChannelName, string Url);

public sealed class DownloadException : Exception
{
    public DownloadException(string message, Exception? inner = null) : base(message, inner) { }
}
