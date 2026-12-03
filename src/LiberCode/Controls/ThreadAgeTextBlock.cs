using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed class ThreadAgeTextBlock : TextBlock
{
    public static readonly StyledProperty<DateTimeOffset?> TimestampProperty =
        AvaloniaProperty.Register<ThreadAgeTextBlock, DateTimeOffset?>(nameof(Timestamp));

    public static readonly StyledProperty<string> FallbackProperty =
        AvaloniaProperty.Register<ThreadAgeTextBlock, string>(nameof(Fallback), "");

    private static readonly DispatcherTimer Clock = new(DispatcherPriority.Background);
    private static event Action<DateTimeOffset>? MinuteChanged;

    static ThreadAgeTextBlock() => Clock.Tick += (_, _) =>
    {
        var now = DateTimeOffset.UtcNow;
        MinuteChanged?.Invoke(now);
        ScheduleNextMinute(now);
    };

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
        var now = DateTimeOffset.UtcNow;
        if (MinuteChanged is null)
        {
            ScheduleNextMinute(now);
            Clock.Start();
        }
        MinuteChanged += Refresh;
        Refresh(now);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        MinuteChanged -= Refresh;
        if (MinuteChanged is null) Clock.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TimestampProperty || change.Property == FallbackProperty)
            Refresh(DateTimeOffset.UtcNow);
    }

    private static void ScheduleNextMinute(DateTimeOffset now) =>
        Clock.Interval = TimeSpan.FromTicks(TimeSpan.TicksPerMinute - now.Ticks % TimeSpan.TicksPerMinute);

    private void Refresh(DateTimeOffset now) => Text = Timestamp is { } timestamp ? FormatAge(now - timestamp) : Fallback;

    internal static string FormatAge(TimeSpan elapsed) => elapsed.TotalMinutes switch
    {
        < 1 => UiText.T("刚刚"),
        < 60 => string.Format(UiText.T("{0} 分钟"), (int)elapsed.TotalMinutes),
        < 1440 => string.Format(UiText.T("{0} 小时"), (int)elapsed.TotalHours),
        _ => string.Format(UiText.T("{0} 天"), (int)elapsed.TotalDays)
    };
}
