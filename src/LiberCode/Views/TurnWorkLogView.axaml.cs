using Avalonia.Controls.Primitives;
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
    private CancellationTokenSource? _viewedImageGalleryLifetime;

    public TurnWorkLogView()
    {
        InitializeComponent();
        _liveElapsed.Tick += (_, _) =>
        {
            if (!_attached || _turn is not { IsLive: true })
            {
                _liveElapsed.Stop();
                return;
            }
            if (IsEffectivelyVisible)
                _turn.NotifyLiveElapsed();
        };
    }

    private async void OpenViewedImageGallery(object? sender, RoutedEventArgs e)
    {
        if (_viewedImageGalleryLifetime is not null || !_attached ||
            sender is not Button { DataContext: SentAttachmentViewModel clicked, IsEffectivelyEnabled: true } button ||
            DataContext is not ChatTurnViewModel turn || !ReferenceEquals(turn, _turn) || !turn.ShowWorkImages ||
            !button.IsEffectivelyVisible || !this.IsVisualAncestorOf(button) ||
            TopLevel.GetTopLevel(button) is not Window { IsVisible: true } owner ||
            !ReferenceEquals(TopLevel.GetTopLevel(this), owner)) return;
        var viewed = turn.ViewedImages;
        if (viewed.Count is 0 or > 32) return;
        var frames = new List<ImagePreviewWindow.ViewedFrame>(viewed.Count);
        var selected = -1;
        foreach (var card in viewed)
        {
            if (card.CachedPreview is not { } bitmap) continue;
            if (ReferenceEquals(clicked, card)) selected = frames.Count;
            frames.Add(new(card.Name, bitmap));
        }
        if (selected < 0) return;
        e.Handled = true;
        using var galleryLifetime = new CancellationTokenSource();
        _viewedImageGalleryLifetime = galleryLifetime;
        try { await ImagePreviewWindow.ShowViewedGalleryAsync(owner, frames.ToArray(), selected, galleryLifetime.Token); }
        finally { _viewedImageGalleryLifetime = null; }
    }

    private async void AwaitRecordedEdit(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TurnActivityViewModel row, IsEffectivelyEnabled: true } button ||
            DataContext is not ChatTurnViewModel turn || TopLevel.GetTopLevel(button) is not Window window ||
            this.FindAncestorOfType<MessagesTimeline>() is not { DataContext: MainWindowViewModel owner } timeline) return;
        bool Mounted() => ReferenceEquals(DataContext, turn) && ReferenceEquals(button.DataContext, row) &&
            ReferenceEquals(timeline.DataContext, owner) && ReferenceEquals(TopLevel.GetTopLevel(button), window) &&
            timeline.IsVisualAncestorOf(this) && this.IsVisualAncestorOf(button) && button.IsEffectivelyVisible;
        e.Handled = true;
        await owner.AwaitRecordedEditAsync(turn, row, Mounted);
    }

    private async void ReviewRecordedEdit(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TurnActivityViewModel row, IsEffectivelyEnabled: true } button ||
            DataContext is not ChatTurnViewModel turn || TopLevel.GetTopLevel(button) is not Window window ||
            this.FindAncestorOfType<MessagesTimeline>() is not { DataContext: MainWindowViewModel owner } timeline) return;
        bool Mounted() => ReferenceEquals(DataContext, turn) && ReferenceEquals(button.DataContext, row) &&
            ReferenceEquals(timeline.DataContext, owner) && ReferenceEquals(TopLevel.GetTopLevel(button), window) &&
            timeline.IsVisualAncestorOf(this) && this.IsVisualAncestorOf(button) && button.IsEffectivelyVisible;
        e.Handled = true;
        await owner.ReviewRecordedEditAsync(turn, row, Mounted);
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
        var owner = TopLevel.GetTopLevel(header);
        if (group.BeginInteractiveToggle(owner is not null) is not { } revision || owner is null)
            return;

        AfterDisclosureFrame(owner, () => group.FinishInteractiveExpansion(revision));
    }

    private void ToggleLiveWorkDisclosure(object? sender, RoutedEventArgs e)
    {
        if (!_attached || sender is not ToggleButton { IsEffectivelyVisible: true } header ||
            !ReferenceEquals(header, LiveTurnWorkDisclosure) ||
            DataContext is not ChatTurnViewModel { IsLive: true } turn ||
            !ReferenceEquals(turn, _turn) || !ReferenceEquals(header.DataContext, turn)) return;

        this.FindAncestorOfType<MessagesTimeline>()?.OnUserWorkDisclosureToggle(turn, header, liveAggregate: true);
        turn.ToggleLiveWorkDisclosure();
        e.Handled = true;
    }

    private void ToggleWorkDisclosure(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ChatTurnViewModel turn || !turn.ToggleWorkCommand.CanExecute(null)) return;
        var timeline = this.FindAncestorOfType<MessagesTimeline>();
        var visit = timeline?.LiveMarkdownDisclosureVisit(turn);
        var workspace = timeline?.DataContext as MainWindowViewModel;
        var parentId = workspace?.ActiveThread?.ThreadId;
        var parentOwned = turn.HasOwnedHistoricalAgentFoldParent(parentId);
        var settledToolOwner = turn.HasOwnedSettledToolVisibility(parentId);
        if (sender is Button header)
            timeline?.OnUserWorkDisclosureToggle(turn, header);
        var owner = TopLevel.GetTopLevel(this);
        var exactHeader = (parentOwned || settledToolOwner) && visit is not null && _attached && owner is not null && ReferenceEquals(_turn, turn) &&
            sender is Button { IsEffectivelyVisible: true } ownedHeader &&
            ReferenceEquals(ownedHeader, this.FindControl<Button>("TurnWorkHeader")) &&
            ReferenceEquals(ownedHeader.DataContext, turn);
        var revision = turn.BeginInteractiveWorkToggle(owner is not null);
        if (exactHeader && _attached && ReferenceEquals(DataContext, turn) && ReferenceEquals(_turn, turn) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), owner) &&
            ReferenceEquals(this.FindAncestorOfType<MessagesTimeline>(), timeline) &&
            timeline?.LiveMarkdownDisclosureVisit(turn) == visit &&
            ReferenceEquals(timeline?.DataContext, workspace) && workspace?.ActiveThread?.ThreadId == parentId &&
            sender is Button { IsEffectivelyVisible: true } currentHeader &&
            ReferenceEquals(currentHeader, this.FindControl<Button>("TurnWorkHeader")) &&
            ReferenceEquals(currentHeader.DataContext, turn))
        {
            if (parentOwned && turn.HasOwnedHistoricalAgentFoldParent(parentId))
                turn.UpdateOwnedHistoricalAgentFoldFromHeader();
            if (settledToolOwner && turn.HasOwnedSettledToolVisibility(parentId))
                workspace?.ApplyOwnedSettledToolVisibilityAfterHeader(turn, parentId);
        }
        if (revision is { } pending && owner is not null)
            AfterDisclosureFrame(owner, () => turn.FinishInteractiveWorkExpansion(pending));
    }

    private static void AfterDisclosureFrame(TopLevel owner, Action present)
    {
        // Paint the expanded header and lightweight placeholder on this frame, then
        // realize the virtualized rows immediately on the very next frame (matching T3).
        owner.RequestAnimationFrame(_ => present());
        DispatcherTimer.RunOnce(present, TimeSpan.FromMilliseconds(32), DispatcherPriority.Loaded);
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
        if (!_attached || !ReferenceEquals(DataContext, _turn)) _viewedImageGalleryLifetime?.Cancel();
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
        if (ReferenceEquals(sender, _turn))
        {
            if (e.PropertyName == nameof(ChatTurnViewModel.ViewedImages) ||
                ((e.PropertyName is nameof(ChatTurnViewModel.ShowWorkImages) or null) && _turn?.ShowWorkImages != true))
                _viewedImageGalleryLifetime?.Cancel();
        }
        if (e.PropertyName is nameof(ChatTurnViewModel.IsLive) or null)
            UpdateTimer();
    }

    private void UpdateTimer()
    {
        var active = _attached && _turn is { IsLive: true };
        if (!active)
        {
            _liveElapsed.Stop();
            return;
        }

        if (_liveElapsed.IsEnabled) return;
        if (IsEffectivelyVisible)
            _turn!.NotifyLiveElapsed();
        _liveElapsed.Start();
    }
}
