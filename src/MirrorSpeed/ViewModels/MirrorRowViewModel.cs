using System.Windows;
using MirrorSpeed.Models;
using System.Windows.Media;

namespace MirrorSpeed.ViewModels;

/// <summary>设置页中单个镜像的展示模型。</summary>
public sealed class MirrorRowViewModel : ObservableObject
{
    public MirrorConfig Config { get; }

    public MirrorRowViewModel(MirrorConfig config)
    {
        Config = config;
    }

    public bool Enabled
    {
        get => Config.Enabled;
        set
        {
            if (Config.Enabled == value) return;
            Config.Enabled = value;
            OnPropertyChanged();
        }
    }

    public string Name => Config.Name;
    public Brush RouteBrush => RoutePalette.ForRoute(Config.Name, false);
    public string Prefix => Config.NormalizedPrefix;
    public string Note => Config.Note ?? "";
    public Visibility NoteVisibility => string.IsNullOrWhiteSpace(Config.Note) ? Visibility.Collapsed : Visibility.Visible;
    public bool IsCustom => Config.Custom;
    public Visibility CustomBadgeVisibility => Config.Custom ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RemoveVisibility => Config.Custom ? Visibility.Visible : Visibility.Collapsed;

    public string CapabilitiesText
    {
        get
        {
            var list = new List<string>();
            if (Config.Release) list.Add("Release");
            if (Config.Raw) list.Add("Raw");
            if (Config.Archive) list.Add("源码包");
            if (Config.Clone) list.Add("Clone");
            if (Config.Gist) list.Add("Gist");
            if (Config.Api) list.Add("API");
            return list.Count == 0 ? "未声明能力" : string.Join(" · ", list);
        }
    }
}
