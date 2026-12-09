using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

/// <summary>A single clock is shared by attached, active agent rows; completed rows stay frozen.</summary>
public sealed class AgentElapsedTextBlock : TextBlock
{
    public static readonly StyledProperty<DelegatedTaskRecord?> AgentTaskProperty =
        AvaloniaProperty.Register<AgentElapsedTextBlock, DelegatedTaskRecord?>(nameof(AgentTask));
    private static readonly DispatcherTimer Clock = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private static event Action? Tick;
    private readonly TimeProvider _time;
    private bool _attached;
    private bool _subscribed;

    static AgentElapsedTextBlock() => Clock.Tick += (_, _) => Tick?.Invoke();

    public AgentElapsedTextBlock() : this(TimeProvider.System) { }

    internal AgentElapsedTextBlock(TimeProvider time) => _time = time;

    protected override Type StyleKeyOverride => typeof(TextBlock);

    public DelegatedTaskRecord? AgentTask
    {
        get => GetValue(AgentTaskProperty);
        set => SetValue(AgentTaskProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        RefreshSubscription();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        RefreshSubscription();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AgentTaskProperty || change.Property == IsVisibleProperty) RefreshSubscription();
    }

    private void RefreshSubscription()
    {
        var subscribe = _attached && IsVisible && AgentTask is { IsActive: true, StartedAt: not null };
        if (subscribe != _subscribed)
        {
            _subscribed = subscribe;
            if (subscribe)
            {
                if (Tick is null) Clock.Start();
                Tick += Refresh;
            }
            else
            {
                Tick -= Refresh;
                if (Tick is null) Clock.Stop();
            }
        }
        if (_attached) Refresh();
    }

    private void Refresh() => Text = AgentTask is { } task &&
        ChildConversationState.Elapsed(task, _time.GetUtcNow()) is { } elapsed
        ? TimelineWorkText.Duration((long)elapsed.TotalMilliseconds) : "";
}
