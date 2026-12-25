using System.Windows;
using System.Windows.Controls;

namespace MirrorSpeed.Controls;

public enum NeuDepth
{
    /// <summary>凸起：左上高光 + 右下阴影（双层柔和阴影）。</summary>
    Raised,
    /// <summary>轻凸起：仅一层浅阴影 + 高光描边，适合列表里的大量卡片。</summary>
    Soft,
    /// <summary>凹陷：内阴影质感，用于输入框、提示条等。</summary>
    Inset,
    /// <summary>纯平：无阴影，仅细描边。</summary>
    Flat
}

/// <summary>Neumorphism 风格容器：灰度面板 + 可调深度的柔和阴影。样式与模板在 Themes/Theme.xaml。</summary>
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
