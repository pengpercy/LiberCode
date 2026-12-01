using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using LiberCode.Helpers;

namespace LiberCode.Controls;

public sealed class AnimatedDisclosure : Decorator
{
    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<AnimatedDisclosure, bool>(nameof(IsExpanded));

    public static readonly StyledProperty<Orientation> OrientationProperty =
        AvaloniaProperty.Register<AnimatedDisclosure, Orientation>(nameof(Orientation), Orientation.Vertical);

    private const double DurationMilliseconds = 200;
    private double _progress;
    private double _startProgress;
    private long _started;
    private bool _framePending;

    static AnimatedDisclosure() => AffectsMeasure<AnimatedDisclosure>(OrientationProperty);

    public AnimatedDisclosure()
    {
        ClipToBounds = true;
        UpdateProgress(0);
    }

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public Orientation Orientation
    {
        get => GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsExpandedProperty)
            return;

        IsHitTestVisible = IsExpanded;
        KeyboardNavigation.SetTabNavigation(this, IsExpanded ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);

        if (TopLevel.GetTopLevel(this) is not { } topLevel || !IsLoaded ||
            Parent is Visual { IsEffectivelyVisible: false } || DesktopWindowChrome.PrefersReducedMotion())
        {
            _started = 0;
            UpdateProgress(IsExpanded ? 1 : 0);
            return;
        }

        // Start at the current size so a new toggle can reverse the transition in place.
        _startProgress = _progress;
        _started = Stopwatch.GetTimestamp();
        IsVisible = true;
        if (!_framePending)
            RequestFrame(topLevel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _started = 0;
        UpdateProgress(IsExpanded ? 1 : 0);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // Clip full-size content so text wrapping, nested lists, and scroll offsets stay stable.
        if (Orientation == Orientation.Horizontal)
        {
            var content = base.MeasureOverride(new Size(double.PositiveInfinity, availableSize.Height));
            return new Size(content.Width * _progress, content.Height);
        }

        var natural = base.MeasureOverride(new Size(availableSize.Width, double.PositiveInfinity));
        return new Size(natural.Width, natural.Height * _progress);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is { } child)
        {
            var bounds = Orientation == Orientation.Horizontal
                ? new Rect(finalSize.Width - child.DesiredSize.Width, 0, child.DesiredSize.Width, finalSize.Height)
                : new Rect(0, 0, finalSize.Width, child.DesiredSize.Height);
            child.Arrange(bounds);
        }
        return finalSize;
    }

    private void RequestFrame(TopLevel topLevel)
    {
        _framePending = true;
        topLevel.RequestAnimationFrame(_ => AnimateFrame(topLevel));
    }

    private void AnimateFrame(TopLevel topLevel)
    {
        _framePending = false;
        if (_started == 0)
            return;

        var elapsed = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
        var fraction = Math.Min(1, elapsed / DurationMilliseconds);
        var eased = 1 - Math.Pow(1 - fraction, 3);
        var target = IsExpanded ? 1 : 0;
        UpdateProgress(fraction == 1 ? target : _startProgress + (target - _startProgress) * eased);

        if (fraction < 1)
            RequestFrame(topLevel);
        else
            _started = 0;
    }

    private void UpdateProgress(double progress)
    {
        _progress = progress;
        IsVisible = IsExpanded || progress > 0;
        InvalidateMeasure();
    }
}
