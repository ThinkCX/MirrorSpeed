using System.Windows;
using System.Windows.Controls;

namespace MirrorSpeed.Controls;

public enum NeuDepth
{
    /// <summary>悬浮：柔和环境阴影 + 接触阴影，适合主卡片。</summary>
    Raised,
    /// <summary>轻抬升：单层浅阴影 + 高光描边，适合列表与子卡片。</summary>
    Soft,
    /// <summary>内凹：浅灰底与柔和内边框，用于输入框、提示条等。</summary>
    Inset,
    /// <summary>纯平：无阴影，仅细描边。</summary>
    Flat
}

/// <summary>轻材质容器：圆角、柔和阴影和细描边；样式与模板在 Themes/Theme.xaml。</summary>
public class NeuSurface : ContentControl
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(NeuSurface), new PropertyMetadata(new CornerRadius(16)));

    public static readonly DependencyProperty DepthProperty = DependencyProperty.Register(
        nameof(Depth), typeof(NeuDepth), typeof(NeuSurface), new PropertyMetadata(NeuDepth.Soft));

    public static readonly DependencyProperty HighlightOnFocusProperty = DependencyProperty.Register(
        nameof(HighlightOnFocus), typeof(bool), typeof(NeuSurface), new PropertyMetadata(false));

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public NeuDepth Depth
    {
        get => (NeuDepth)GetValue(DepthProperty);
        set => SetValue(DepthProperty, value);
    }

    public bool HighlightOnFocus
    {
        get => (bool)GetValue(HighlightOnFocusProperty);
        set => SetValue(HighlightOnFocusProperty, value);
    }
}
