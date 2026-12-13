using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private List<(int Index, TurnActivityViewModel Row, SentAttachmentViewModel Card)>? _viewed;
    public IReadOnlyList<SentAttachmentViewModel> ViewedImages { get; private set; } = [];

    internal void ObserveViewedImage(ToolActivityProjection projection, ProviderStreamEvent evt,
        IReadOnlyList<MessageAttachment> sent, string? currentTurn)
    {
        if (!IsLive || currentTurn is null || currentTurn != evt.NativeTurnId ||
            evt is not { Kind: ProviderStreamEventKind.ToolCallCompleted, ToolFailed: false,
                Activity: ActivityKind.ReadOrSearch, CodexViewedImageIndex: { } index } ||
            (uint)index >= (uint)sent.Count || !sent[index].IsImage ||
            projection.CompletedIndex(evt.ActivityId) is not { } position ||
            (uint)position >= (uint)VisibleActivities.Count ||
            VisibleActivities[position] is not { Item.Kind: ActivityKind.ReadOrSearch,
                Item.Lifecycle: TurnActivityLifecycle.Completed } row) return;

        // The sent gallery can deduplicate identical cards. Match the exact
        // in-memory record, not its basename or a provider-supplied path.
        for (var i = 0; i < SentAttachmentRecords.Count; i++)
        {
            if (!ReferenceEquals(SentAttachmentRecords[i], sent[index])) continue;
            var card = MessageAttachments[i];
            _viewed ??= [];
            if (_viewed.Any(entry => entry.Card == card || entry.Row == row)) return;
            _viewed.Add((position, row, card));
            RefreshViewedImages();
            return;
        }
    }

    private void RefreshViewedImages()
    {
        if (_viewed is null) return;
        _viewed.RemoveAll(entry => entry.Index >= VisibleActivities.Count || VisibleActivities[entry.Index] != entry.Row ||
            entry.Row.Item.Lifecycle != TurnActivityLifecycle.Completed);
        var visible = _viewed.Where(entry => !HideTool(entry.Row.Item)).Select(entry => entry.Card);
        if (ViewedImages.SequenceEqual(visible)) return;
        ViewedImages = visible.ToArray();
        OnPropertyChanged(nameof(ViewedImages));
    }
}
