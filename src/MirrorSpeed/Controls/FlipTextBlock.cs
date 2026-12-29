using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MirrorSpeed.Controls;

/// <summary>
/// A text readout that briefly tips around its horizontal axis when a discrete value changes.
/// High-frequency numeric values keep the plain TextBlock so they never flicker.
/// </summary>
public sealed class FlipTextBlock : TextBlock
{
    private readonly ScaleTransform _flip = new(1, 1);

    static FlipTextBlock()
    {
        TextProperty.OverrideMetadata(
            typeof(FlipTextBlock),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.None, OnTextChanged));
    }

    public FlipTextBlock()
    {
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = _flip;
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FlipTextBlock label) return;
        if (e.OldValue is not string oldText || e.NewValue is not string newText) return;
        if (string.IsNullOrEmpty(oldText) || string.Equals(oldText, newText, StringComparison.Ordinal)) return;
        if (!SystemParameters.ClientAreaAnimation) return;

        var duration = new Duration(TimeSpan.FromMilliseconds(190));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        label._flip.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.32, 1, duration) { EasingFunction = ease });
        label.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0.55, 1, new Duration(TimeSpan.FromMilliseconds(130))) { EasingFunction = ease });
    }
}
