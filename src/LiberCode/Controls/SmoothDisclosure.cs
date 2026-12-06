using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LiberCode.Helpers;

namespace LiberCode.Controls;

/// <summary>
/// GPU-only fade-and-slide disclosure that avoids per-frame layout reflows,
/// keeping virtualized timelines and live streaming turns responsive.
/// </summary>
public sealed class SmoothDisclosure : Decorator
{
    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<SmoothDisclosure, bool>(nameof(IsExpanded));

    private const double DurationMilliseconds = 115;
    private const double SlideOffsetPixels = 5;

    private readonly TranslateTransform _slide = new();
    private long _started;
    private bool _framePending;

    public SmoothDisclosure()
    {
        IsVisible = false;
        IsHitTestVisible = false;
    }

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsExpandedProperty) return;

        var expanded = IsExpanded;
        IsVisible = expanded;
        IsHitTestVisible = expanded;
        KeyboardNavigation.SetTabNavigation(this, expanded ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);

        if (!expanded)
        {
            StopAnimation();
            return;
        }

        if (TopLevel.GetTopLevel(this) is not { } topLevel || !IsLoaded ||
            Parent is Visual { IsEffectivelyVisible: false } || DesktopWindowChrome.PrefersReducedMotion())
        {
            StopAnimation();
            return;
        }

        _started = Stopwatch.GetTimestamp();
        Opacity = 0;
        _slide.Y = -SlideOffsetPixels;
        RenderTransform = _slide;
        if (!_framePending)
            RequestFrame(topLevel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StopAnimation();
    }

    private void RequestFrame(TopLevel topLevel)
    {
        _framePending = true;
        topLevel.RequestAnimationFrame(_ => AnimateFrame(topLevel));
    }

    private void AnimateFrame(TopLevel topLevel)
    {
        _framePending = false;
        if (_started == 0 || !IsExpanded) return;

        var elapsed = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
        var fraction = Math.Min(1.0, elapsed / DurationMilliseconds);
        var eased = 1.0 - Math.Pow(1.0 - fraction, 3);
        Opacity = eased;
        _slide.Y = -SlideOffsetPixels * (1.0 - eased);

        if (fraction < 1.0)
            RequestFrame(topLevel);
        else
            StopAnimation();
    }

    private void StopAnimation()
    {
        _started = 0;
        Opacity = 1;
        _slide.Y = 0;
        RenderTransform = null;
    }
}
