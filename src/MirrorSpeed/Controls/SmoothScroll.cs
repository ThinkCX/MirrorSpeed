using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace MirrorSpeed.Controls;

/// <summary>给 ScrollViewer 提供平滑的鼠标滚轮滚动。</summary>
public static class SmoothScroll
{
    private sealed class ScrollState
    {
        public double Target;
        public bool Animating;
    }

    private static readonly ConditionalWeakTable<ScrollViewer, ScrollState> States = new();

    private static readonly DependencyProperty AnimatedOffsetProperty = DependencyProperty.RegisterAttached(
        "AnimatedOffset", typeof(double), typeof(SmoothScroll),
        new PropertyMetadata(0.0, OnAnimatedOffsetChanged));

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SmoothScroll),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    /// <summary>以缓动动画滚动到指定纵向偏移。</summary>
    public static void AnimateTo(ScrollViewer sv, double target, int durationMs = 520)
    {
        target = Math.Max(0, target);
        var state = States.GetOrCreateValue(sv);
        state.Target = target;
        state.Animating = false;

        double from = sv.VerticalOffset;
        if (!SystemParameters.ClientAreaAnimation || Math.Abs(from - target) < 0.5)
        {
            sv.SetValue(AnimatedOffsetProperty, target);
            return;
        }

        sv.SetValue(AnimatedOffsetProperty, from);
        var animation = new DoubleAnimation(from, target, new Duration(TimeSpan.FromMilliseconds(durationMs)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        animation.Completed += (_, _) => sv.SetValue(AnimatedOffsetProperty, target);
        sv.BeginAnimation(AnimatedOffsetProperty, animation);
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer sv) return;
        if ((bool)e.NewValue) sv.PreviewMouseWheel += OnPreviewMouseWheel;
        else sv.PreviewMouseWheel -= OnPreviewMouseWheel;
    }

    private static void OnAnimatedOffsetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScrollViewer sv)
            sv.ScrollToVerticalOffset((double)e.NewValue);
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        if (sv.ScrollableHeight <= 0.01) return;

        var state = States.GetOrCreateValue(sv);
        if (!state.Animating || Math.Abs((double)sv.GetValue(AnimatedOffsetProperty) - sv.VerticalOffset) > 400)
        {
            state.Target = sv.VerticalOffset;
            sv.SetValue(AnimatedOffsetProperty, sv.VerticalOffset);
        }

        e.Handled = true;
        state.Target = Math.Clamp(state.Target - e.Delta * 0.82, 0, sv.ScrollableHeight);

        if (!SystemParameters.ClientAreaAnimation)
        {
            state.Animating = false;
            sv.SetValue(AnimatedOffsetProperty, state.Target);
            return;
        }

        var animation = new DoubleAnimation(state.Target, new Duration(TimeSpan.FromMilliseconds(260)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        state.Animating = true;
        animation.Completed += (_, _) =>
        {
            state.Animating = false;
            sv.SetValue(AnimatedOffsetProperty, state.Target);
        };
        sv.BeginAnimation(AnimatedOffsetProperty, animation);
    }
}
