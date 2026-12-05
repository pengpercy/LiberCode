using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace LiberCode.Controls;

public sealed class WorkGroupScrollViewer : ScrollViewer
{
    private const double CompactHeightLimit = 288;
    private const double CollapsedStepHeight = 24;
    private const double LiveEdgeTolerance = 4;
    private const double OffsetEpsilon = 0.01;

    public static readonly StyledProperty<bool> FollowLiveProperty =
        AvaloniaProperty.Register<WorkGroupScrollViewer, bool>(nameof(FollowLive));

    public static readonly StyledProperty<int> EstimatedEntryCountProperty =
        AvaloniaProperty.Register<WorkGroupScrollViewer, int>(nameof(EstimatedEntryCount));

    public static readonly DirectProperty<WorkGroupScrollViewer, double> PlaceholderHeightProperty =
        AvaloniaProperty.RegisterDirect<WorkGroupScrollViewer, double>(nameof(PlaceholderHeight), viewer => viewer.PlaceholderHeight);

    private double _placeholderHeight;
    private TopLevel? _window;
    private bool _followAtBottom = true;
    private bool _followQueued;
    private int _followRevision;

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    public bool FollowLive
    {
        get => GetValue(FollowLiveProperty);
        set => SetValue(FollowLiveProperty, value);
    }

    public int EstimatedEntryCount
    {
        get => GetValue(EstimatedEntryCountProperty);
        set => SetValue(EstimatedEntryCountProperty, value);
    }

    public double PlaceholderHeight => _placeholderHeight;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this);
        if (_window is not null)
            _window.PropertyChanged += OnWindowPropertyChanged;
        UpdateHeightLimit();
        ResetFollow();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null)
            _window.PropertyChanged -= OnWindowPropertyChanged;
        _window = null;
        ResetFollow();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        ResetFollow();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FollowLiveProperty)
            ResetFollow();
        else if (change.Property == EstimatedEntryCountProperty || change.Property == MaxHeightProperty)
            UpdatePlaceholderHeight();
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TopLevel.ClientSizeProperty)
            UpdateHeightLimit();
    }

    private void UpdateHeightLimit()
    {
        var windowHeight = _window?.ClientSize.Height ?? 0;
        // Keep the nested scroll surface bounded even with several large expanded
        // results. Resizing uses only the top-level size; it never walks work rows.
        MaxHeight = windowHeight > 0 ? Math.Min(CompactHeightLimit, windowHeight / 2) : CompactHeightLimit;
    }

    private void UpdatePlaceholderHeight() =>
        SetAndRaise(PlaceholderHeightProperty, ref _placeholderHeight,
            Math.Min(Math.Min(MaxHeight, CompactHeightLimit), Math.Max(0, EstimatedEntryCount) * CollapsedStepHeight));

    private void ResetFollow()
    {
        _followRevision++;
        _followQueued = false;
        _followAtBottom = Viewport.Height <= 0 || DistanceToBottom() <= LiveEdgeTolerance;
    }

    private double DistanceToBottom() => Math.Max(0, Extent.Height - Viewport.Height - Offset.Y);

    protected override void OnScrollChanged(ScrollChangedEventArgs e)
    {
        base.OnScrollChanged(e);
        if (!FollowLive || !IsEffectivelyVisible || Viewport.Height <= 0)
            return;

        var distance = DistanceToBottom();
        if (distance <= LiveEdgeTolerance)
        {
            _followAtBottom = true;
            return;
        }

        // Growth can change the scroll offset and extent in the same layout pass.
        // An offset moving away from the end takes precedence over following it.
        if (e.OffsetDelta.Y < -OffsetEpsilon)
        {
            _followAtBottom = false;
            return;
        }

        if (e.ExtentDelta.Y > OffsetEpsilon || e.ViewportDelta.Y < -OffsetEpsilon)
        {
            if (_followAtBottom) QueueFollowBottom();
        }
        else if (Math.Abs(e.OffsetDelta.Y) > OffsetEpsilon)
        {
            _followAtBottom = false;
        }
    }

    private void QueueFollowBottom()
    {
        if (_followQueued) return;
        _followQueued = true;
        var revision = _followRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _followRevision) return;
            _followQueued = false;
            if (_followAtBottom && FollowLive && _window is not null && IsEffectivelyVisible)
                ScrollToEnd();
        }, DispatcherPriority.Render);
    }
}
