using System.Windows;
using System.Windows.Media;
using MirrorSpeed.Models;

namespace MirrorSpeed.ViewModels;

public enum ChannelStatus { Unknown, Checking, Available, Failed }

public sealed class ChannelViewModel : ObservableObject
{
    private static readonly Brush UnknownBrush = Freeze(Color.FromRgb(0x7C, 0x89, 0xA8));
    private static readonly Brush CheckingBrush = Freeze(Color.FromRgb(0xF5, 0xB8, 0x4A));
    private static readonly Brush AvailableBrush = Freeze(Color.FromRgb(0x3D, 0xDC, 0x97));
    private static readonly Brush FailedBrush = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));

    private ChannelStatus _status = ChannelStatus.Unknown;
    private long _elapsedMs;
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

    /// <summary>下载时保存的文件名与预期大小（由界面层在分析完成后填入）。</summary>
    public string FileName { get; set; } = "";
    public long? ExpectedSize { get; set; }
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
            if (SetProperty(ref _elapsedMs, value)) OnPropertyChanged(nameof(StatusText));
        }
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
        ChannelStatus.Checking => "测速中…",
        ChannelStatus.Available => $"可用 · {FormatMs(ElapsedMs)}",
        ChannelStatus.Failed => string.IsNullOrWhiteSpace(Error) ? "不可用" : $"不可用 · {Error}",
        _ => ""
    };

    public string StatusDetail => string.IsNullOrWhiteSpace(Option.Note) ? StatusText : $"{Option.Note}\n{StatusText}";

    public Brush StatusBrush => Status switch
    {
        ChannelStatus.Checking => CheckingBrush,
        ChannelStatus.Available => AvailableBrush,
        ChannelStatus.Failed => FailedBrush,
        _ => UnknownBrush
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
        Status = ChannelStatus.Checking;
    }

    public void SetResult(bool ok, long elapsedMs, string? error)
    {
        ElapsedMs = elapsedMs;
        Error = ok ? null : error;
        Status = ok ? ChannelStatus.Available : ChannelStatus.Failed;
    }

    private void RaiseStatus()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusBrush));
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
