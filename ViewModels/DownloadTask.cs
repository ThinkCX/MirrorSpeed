using System.Windows;
using System.Windows.Media;
using MirrorSpeed.Models;
using MirrorSpeed.Services;

namespace MirrorSpeed.ViewModels;

public enum DownloadStatus { Queued, Downloading, Completed, Failed, Canceled }

public sealed class DownloadTask : ObservableObject
{
    private static readonly Brush QueuedBrush = Freeze(Color.FromRgb(0x9A, 0xA8, 0xCC));
    private static readonly Brush ActiveBrush = Freeze(Color.FromRgb(0x7C, 0x9C, 0xFF));
    private static readonly Brush SuccessBrush = Freeze(Color.FromRgb(0x3D, 0xDC, 0x97));
    private static readonly Brush DangerBrush = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly Brush WarningBrush = Freeze(Color.FromRgb(0xF5, 0xB8, 0x4A));

    private DownloadStatus _status = DownloadStatus.Queued;
    private string _statusText = "排队中";
    private double _progress;
    private long _bytesReceived;
    private long? _totalBytes;
    private double _speed;
    private string _currentChannel = "";
    private string _errorMessage = "";

    private static Brush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string FileName { get; init; } = "";
    public string SavePath { get; init; } = "";
    public string PartPath => SavePath + ".part";
    public IReadOnlyList<DownloadCandidate> Candidates { get; init; } = Array.Empty<DownloadCandidate>();
    public long? ExpectedSize { get; init; }

    public DownloadStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value)) RaiseComputed();
        }
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public double Progress
    {
        get => _progress;
        set
        {
            if (SetProperty(ref _progress, value)) OnPropertyChanged(nameof(ProgressText));
        }
    }

    public long BytesReceived
    {
        get => _bytesReceived;
        set
        {
            if (SetProperty(ref _bytesReceived, value)) OnPropertyChanged(nameof(ProgressText));
        }
    }

    public long? TotalBytes
    {
        get => _totalBytes;
        set
        {
            if (SetProperty(ref _totalBytes, value)) OnPropertyChanged(nameof(ProgressText));
        }
    }

    public double Speed
    {
        get => _speed;
        set
        {
            if (SetProperty(ref _speed, value)) OnPropertyChanged(nameof(SpeedText));
        }
    }

    public string CurrentChannel
    {
        get => _currentChannel;
        set => SetProperty(ref _currentChannel, value);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        set
        {
            if (SetProperty(ref _errorMessage, value)) OnPropertyChanged(nameof(ErrorVisibility));
        }
    }

    public Brush StatusBrush => Status switch
    {
        DownloadStatus.Completed => SuccessBrush,
        DownloadStatus.Failed => DangerBrush,
        DownloadStatus.Canceled => WarningBrush,
        DownloadStatus.Downloading => ActiveBrush,
        _ => QueuedBrush
    };

    public string ProgressText
    {
        get
        {
            if (TotalBytes is > 0)
                return $"{Progress:0}% · {Formats.Bytes(BytesReceived)} / {Formats.Bytes(TotalBytes.Value)}";
            if (Status == DownloadStatus.Completed && BytesReceived > 0)
                return Formats.Bytes(BytesReceived);
            return BytesReceived > 0 ? $"{Formats.Bytes(BytesReceived)} 已下载" : "等待数据…";
        }
    }

    public string SpeedText
    {
        get
        {
            if (Status == DownloadStatus.Downloading)
            {
                if (Speed <= 0) return "";
                var s = Formats.Speed(Speed);
                if (TotalBytes is long total && Speed > 1024 && total > BytesReceived)
                {
                    var secs = (long)((total - BytesReceived) / Speed);
                    var eta = secs >= 3600 ? $"{secs / 3600}:{secs % 3600 / 60:00}:{secs % 60:00}" : $"{secs / 60:00}:{secs % 60:00}";
                    return $"{s} · 剩余 {eta}";
                }
                return s;
            }
            return Status switch
            {
                DownloadStatus.Completed => "已完成",
                DownloadStatus.Canceled => "可继续",
                DownloadStatus.Failed => "可重试",
                _ => ""
            };
        }
    }

    public Visibility CanCancelVisibility => Status is DownloadStatus.Queued or DownloadStatus.Downloading ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CanResumeVisibility => Status is DownloadStatus.Canceled or DownloadStatus.Failed ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CanOpenFolderVisibility => Status == DownloadStatus.Completed ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CanRemoveVisibility => Status is DownloadStatus.Completed or DownloadStatus.Canceled or DownloadStatus.Failed ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ErrorVisibility => Status == DownloadStatus.Failed && !string.IsNullOrWhiteSpace(ErrorMessage) ? Visibility.Visible : Visibility.Collapsed;

    private void RaiseComputed()
    {
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(CanCancelVisibility));
        OnPropertyChanged(nameof(CanResumeVisibility));
        OnPropertyChanged(nameof(CanOpenFolderVisibility));
        OnPropertyChanged(nameof(CanRemoveVisibility));
        OnPropertyChanged(nameof(ErrorVisibility));
    }
}
