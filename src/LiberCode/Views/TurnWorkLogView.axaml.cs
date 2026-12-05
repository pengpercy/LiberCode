using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class TurnWorkLogView : UserControl
{
    private readonly DispatcherTimer _liveElapsed = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromSeconds(1)
    };
    private ChatTurnViewModel? _turn;
    private bool _attached;
    private bool _watchingLayout;

    public TurnWorkLogView()
    {
        InitializeComponent();
        _liveElapsed.Tick += (_, _) => _turn?.NotifyLiveElapsed();
    }

    private void CiteWorkActivity(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ChatTurnViewModel turn ||
            sender is not Button { DataContext: TurnActivityViewModel activity }) return;
        if (this.FindAncestorOfType<MessagesTimeline>()?.QuoteWorkActivity(turn, activity) == true)
            e.Handled = true;
    }

    private void ToggleGroupDisclosure(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ChatTurnViewModel turn ||
            sender is not Button { DataContext: TurnActivityGroupViewModel group } header ||
            !group.ToggleCommand.CanExecute(null)) return;
        this.FindAncestorOfType<MessagesTimeline>()?.OnUserWorkDisclosureToggle(turn, header);
        group.ToggleCommand.Execute(null);
    }

    private void ToggleWorkDisclosure(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ChatTurnViewModel turn || !turn.ToggleWorkCommand.CanExecute(null)) return;
        if (sender is Button header)
            this.FindAncestorOfType<MessagesTimeline>()?.OnUserWorkDisclosureToggle(turn, header);
        turn.ToggleWorkCommand.Execute(null);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Rebind();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        Rebind();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Rebind();
    }

    private void Rebind()
    {
        if (_turn is not null)
            _turn.PropertyChanged -= OnTurnPropertyChanged;
        _liveElapsed.Stop();
        _turn = _attached ? DataContext as ChatTurnViewModel : null;
        if (_turn is not null)
            _turn.PropertyChanged += OnTurnPropertyChanged;
        UpdateTimer();
    }

    private void OnTurnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChatTurnViewModel.IsLive) or null)
            UpdateTimer();
    }

    private void UpdateTimer()
    {
        var active = _attached && _turn is { IsLive: true };
        // Avalonia does not expose an effective-visibility event to controls.
        // Visibility changes invalidate layout; subscribe only while a turn is live.
        if (active != _watchingLayout)
        {
            if (active) LayoutUpdated += OnLiveLayoutUpdated;
            else LayoutUpdated -= OnLiveLayoutUpdated;
            _watchingLayout = active;
        }
        if (!active || !IsEffectivelyVisible)
        {
            _liveElapsed.Stop();
            return;
        }

        if (_liveElapsed.IsEnabled) return;
        _turn!.NotifyLiveElapsed();
        _liveElapsed.Start();
    }

    private void OnLiveLayoutUpdated(object? sender, EventArgs e) => UpdateTimer();
}
