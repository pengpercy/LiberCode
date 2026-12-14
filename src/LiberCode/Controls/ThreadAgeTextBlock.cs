using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed class ThreadAgeTextBlock : TextBlock
{
    public static readonly StyledProperty<DateTimeOffset?> TimestampProperty =
        AvaloniaProperty.Register<ThreadAgeTextBlock, DateTimeOffset?>(nameof(Timestamp));

    public static readonly StyledProperty<string> FallbackProperty =
        AvaloniaProperty.Register<ThreadAgeTextBlock, string>(nameof(Fallback), "");

    private static readonly DispatcherTimer Clock = new(DispatcherPriority.Background);
    private static readonly HashSet<ThreadAgeTextBlock> Attached = [];
    private static bool _refreshPending;
    private Visual[] _ancestors = [];

    static ThreadAgeTextBlock() => Clock.Tick += (_, _) => RefreshRows();

    protected override Type StyleKeyOverride => typeof(TextBlock);

    public DateTimeOffset? Timestamp
    {
        get => GetValue(TimestampProperty);
        set => SetValue(TimestampProperty, value);
    }

    public string Fallback
    {
        get => GetValue(FallbackProperty);
        set => SetValue(FallbackProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Attached.Add(this);
        // A sidebar or its containing shelf may hide without detaching its rows.
        _ancestors = this.GetVisualAncestors().ToArray();
        foreach (var ancestor in _ancestors) ancestor.PropertyChanged += VisibilityChanged;
        QueueRefresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        foreach (var ancestor in _ancestors) ancestor.PropertyChanged -= VisibilityChanged;
        _ancestors = [];
        Attached.Remove(this);
        if (Attached.Count == 0) Clock.Stop();
        else QueueRefresh();
        base.OnDetachedFromVisualTree(e);
    }

    private static void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == IsVisibleProperty) QueueRefresh();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == TimestampProperty || change.Property == FallbackProperty ||
            change.Property == IsVisibleProperty) && Attached.Contains(this)) QueueRefresh();
    }

    private static void QueueRefresh()
    {
        if (_refreshPending) return;
        _refreshPending = true;
        // Coalesce a complete template/visibility change. Never capture the old
        // row, its owner or a previously calculated deadline in the callback.
        Dispatcher.UIThread.Post(() =>
        {
            _refreshPending = false;
            RefreshRows();
        }, DispatcherPriority.Loaded);
    }

    private static void RefreshRows()
    {
        var started = Environment.TickCount64;
        var now = DateTimeOffset.UtcNow;
        long earliest = long.MaxValue;
        foreach (var row in Attached.ToArray())
        {
            if (!row.IsEffectivelyVisible || !Attached.Contains(row)) continue;
            if (row.Timestamp is not { } stamp)
            {
                row.Text = row.Fallback;
                continue;
            }

            var age = ThreadRelativeAge.At(stamp, now);
            row.Text = UiText.IsEnglish ? age.CompactLabel : age.Count == 0 ? UiText.T("刚刚") :
                string.Format(age.UnitTicks switch
                {
                    TimeSpan.TicksPerMinute => UiText.T("{0} 分钟"),
                    TimeSpan.TicksPerHour => UiText.T("{0} 小时"),
                    _ => UiText.T("{0} 天")
                }, age.Count);
            earliest = Math.Min(earliest, started + age.MillisecondsUntilChange);
        }

        if (earliest == long.MaxValue || Attached.Count == 0) Clock.Stop();
        else
        {
            Clock.Interval = TimeSpan.FromMilliseconds(Math.Max(1, earliest - Environment.TickCount64));
            Clock.Start();
        }
    }
}
