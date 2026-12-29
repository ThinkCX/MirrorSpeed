using System.Windows;
using System.Windows.Media;
using MirrorSpeed.Models;
using MirrorSpeed.Services;

namespace MirrorSpeed.ViewModels;

public enum ChannelStatus { Unknown, Checking, Available, Failed }

public sealed class ChannelViewModel : ObservableObject
{
    private static readonly Brush UnknownBrush = Freeze(Color.FromRgb(0x59, 0x68, 0x6D));
    private static readonly Brush CheckingBrush = Freeze(Color.FromRgb(0x8B, 0x58, 0x06));
    private static readonly Brush AvailableBrush = Freeze(Color.FromRgb(0x11, 0x6E, 0x5B));
    private static readonly Brush FailedBrush = Freeze(Color.FromRgb(0xA9, 0x2F, 0x2A));

    private ChannelStatus _status = ChannelStatus.Unknown;
    private long _elapsedMs;
    private double _throughputBps;
    private bool _supportsRange;
    private long? _totalBytes;
    private string? _etag;
    private string? _error;
    private bool _isFastest;

    public ChannelOption Option { get; }
    public bool IsPill { get; }

    public string Name => Option.Name;
    public string Url => Option.Url;
    public string KindLabel => Option.KindLabel;
    public bool IsDirect => Option.IsDirect;
    public bool IsCommand => Option.Command != null;
    public string DisplayUrl => Option.Command ?? Option.Url;
    public string IconGlyph => IsDirect ? "\uE774" : Name == "jsDelivr" ? "\uE753" : "\uE896";
    public Brush RouteBrush => RoutePalette.ForRoute(Name, IsDirect);

    /// <summary>下载时保存的文件名、预期大小与官方摘要（由界面层在分析完成后填入）。</summary>
    public string FileName { get; set; } = "";
    public long? ExpectedSize { get; set; }
    public string? ExpectedSha256 { get; set; }

    public string PillTooltip => IsCommand
        ? $"点击复制克隆命令（{Name}）\n{Option.Command}"
        : $"点击通过 {Name} 下载\n{Url}";
    public string FullTooltip => $"{Name}{(string.IsNullOrWhiteSpace(Option.Note) ? "" : " · " + Option.Note)}\n{DisplayUrl}";

    public ChannelStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value)) RaiseStatus();
        }
    }

    public long ElapsedMs
    {
        get => _elapsedMs;
        set
        {
            if (SetProperty(ref _elapsedMs, value)) RaiseStatus();
        }
    }

    public double ThroughputBps
    {
        get => _throughputBps;
        set
        {
            if (SetProperty(ref _throughputBps, value)) RaiseStatus();
        }
    }

    public bool SupportsRange
    {
        get => _supportsRange;
        set => SetProperty(ref _supportsRange, value);
    }

    public long? TotalBytes
    {
        get => _totalBytes;
        set => SetProperty(ref _totalBytes, value);
    }

    public string? ETag
    {
        get => _etag;
        set => SetProperty(ref _etag, value);
    }

    public string? Error
    {
        get => _error;
        set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusDetail));
            }
        }
    }

    public bool IsFastest
    {
        get => _isFastest;
        set
        {
            if (SetProperty(ref _isFastest, value)) OnPropertyChanged(nameof(FastestVisibility));
        }
    }

    public string StatusText => Status switch
    {
        ChannelStatus.Unknown => "未测速",
        ChannelStatus.Checking => "吞吐测速中…",
        ChannelStatus.Available => ThroughputBps > 0
            ? $"可用 · {Formats.Speed(ThroughputBps)}"
            : "可用",
        ChannelStatus.Failed => string.IsNullOrWhiteSpace(Error) ? "不可用" : $"不可用 · {Error}",
        _ => ""
    };

    public string StatusDetail
    {
        get
        {
            var lines = new List<string>();
            if (!string.IsNullOrWhiteSpace(Option.Note)) lines.Add(Option.Note!);
            if (Status == ChannelStatus.Available)
            {
                var measured = ThroughputBps > 0 ? $"实测吞吐 {Formats.Speed(ThroughputBps)}" : "实测可用";
                measured += $" · 首字节 {FormatMs(ElapsedMs)}";
                measured += SupportsRange ? " · 支持 Range 分段" : " · 单流下载";
                lines.Add(measured);
            }
            else if (Status == ChannelStatus.Checking)
            {
                lines.Add("正在下载最多 256KB 样本测量吞吐…");
            }
            else
            {
                lines.Add(StatusText);
            }
            return string.Join("\n", lines);
        }
    }

    public Brush StatusBrush => Status switch
    {
        ChannelStatus.Checking => CheckingBrush,
        ChannelStatus.Available => AvailableBrush,
        ChannelStatus.Failed => FailedBrush,
        _ => UnknownBrush
    };

    public string StatusGlyph => Status switch
    {
        ChannelStatus.Checking => "↻",
        ChannelStatus.Available => "●",
        ChannelStatus.Failed => "×",
        _ => "○"
    };

    public Visibility CanTestVisibility => IsCommand ? Visibility.Collapsed : Visibility.Visible;
    public Visibility CanDownloadVisibility => IsCommand ? Visibility.Collapsed : Visibility.Visible;
    public Visibility FastestVisibility => IsFastest ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DirectBadgeVisibility => IsDirect ? Visibility.Visible : Visibility.Collapsed;

    public ChannelViewModel(ChannelOption option, bool isPill = false)
    {
        Option = option;
        IsPill = isPill;
    }

    public void BeginChecking()
    {
        Error = null;
        ElapsedMs = 0;
        ThroughputBps = 0;
        SupportsRange = false;
        TotalBytes = null;
        ETag = null;
        Status = ChannelStatus.Checking;
    }

    public void SetResult(ProbeResult result)
    {
        ElapsedMs = result.TtfbMs;
        ThroughputBps = result.Ok ? result.BytesPerSecond : 0;
        SupportsRange = result.Ok && result.SupportsRange;
        TotalBytes = result.TotalBytes;
        ETag = result.ETag;
        Error = result.Ok ? null : result.Error;
        Status = result.Ok ? ChannelStatus.Available : ChannelStatus.Failed;
    }

    private void RaiseStatus()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(StatusGlyph));
        OnPropertyChanged(nameof(StatusDetail));
    }

    private static string FormatMs(long ms) => ms < 1000 ? $"{ms} ms" : $"{ms / 1000.0:0.00} s";

    private static Brush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
