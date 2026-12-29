using System.Collections.ObjectModel;
using System.Windows;

namespace MirrorSpeed.ViewModels;

/// <summary>Release 附件 / Gist 文件的展示模型：一个文件 + 多条可下载通道（药丸按钮 + 可展开的详细通道）。</summary>
public sealed class AssetViewModel : ObservableObject
{
    private bool _isExpanded;

    public string Name { get; init; } = "";
    public string MetaText { get; init; } = "";
    public string AllLinksText { get; init; } = "";
    public ObservableCollection<ChannelViewModel> Channels { get; } = new();

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(DetailVisibility));
                OnPropertyChanged(nameof(ExpandGlyph));
                OnPropertyChanged(nameof(ExpandLabel));
            }
        }
    }

    public Visibility DetailVisibility => _isExpanded ? Visibility.Visible : Visibility.Collapsed;
    public string ExpandGlyph => _isExpanded ? "\uE70E" : "\uE70D";
    public string ExpandLabel => _isExpanded ? "收起" : "全部通道";
}
