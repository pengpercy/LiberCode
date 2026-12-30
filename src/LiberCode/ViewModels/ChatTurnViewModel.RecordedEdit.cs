using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    // Keep provider-authored text out of history, search, citations and file routes.
    // The preview lives only on its own currently mounted activity model.
    private int _recordedEditCharacters;

    internal event Action<TurnActivityViewModel, PendingRecordedEditOffer, LiveRecordedEditTarget>? PendingRecordedEditSettled;

    // Only the local Codex projection calls this, after reconciling the activity
    // and projecting any completed patch. No pending row holds a file reference.
    internal void ObservePendingRecordedEdit(ToolActivityProjection projection, ProviderStreamEvent evt,
        string workspace, string threadId, DateTimeOffset observedAt)
    {
        if (!IsLive || IsReadOnlyConversation || Record.IsInherited ||
            evt is not { IsOwnedCodexRecordedEdit: true, Activity: ActivityKind.FileEdit, ToolName: "file_change",
                ActivityId: { Length: > 0 and <= 512 } itemId } ||
            string.IsNullOrWhiteSpace(itemId) || itemId.Any(char.IsControl) ||
            evt.Kind is not (ProviderStreamEventKind.ToolCallStarted or ProviderStreamEventKind.ToolCallCompleted)) return;

        var starting = evt.Kind == ProviderStreamEventKind.ToolCallStarted;
        var index = starting ? projection.RunningIndex(itemId) : projection.CompletedIndex(itemId);
        if (index is not { } position || (uint)position >= (uint)VisibleActivities.Count ||
            VisibleActivities[position] is not { IsEdit: true, Item.Id.Length: > 0 } row) return;

        if (starting)
        {
            if (row.PendingRecordedOffer is null && row.Item.Lifecycle == TurnActivityLifecycle.Running &&
                evt.ChangedFiles is [var file] && row.Item.ChangedFiles is [var displayed] && displayed == file &&
                RecordedEditSource.FromActivity(workspace, file) is { } locallyNamed)
                row.SetPendingRecordedOffer(new(new(threadId, Record.TurnId, itemId), row.Item.Id,
                    locallyNamed.Root, locallyNamed.Label));
            return;
        }

        if (row.PendingRecordedOffer is not { } offer || offer.LocalRowId != row.Item.Id ||
            offer.Target.ThreadId != threadId || offer.Target.RunId != Record.TurnId || offer.Target.ItemId != itemId)
            return;
        var observation = new LiveRecordedEditObservation(threadId, Record.TurnId, itemId, ActivityKind.FileEdit,
            row.Item.Lifecycle, observedAt);
        var target = offer.Target.Resolve(observation);
        PendingRecordedEditSettled?.Invoke(row, offer, target);
        row.SetPendingRecordedOffer(null);
    }

    internal void ObserveRecordedEdit(ToolActivityProjection projection, ProviderStreamEvent evt, string workspace) =>
        ObserveOwnedRecordedEdit(projection, evt, workspace, allowsTruncatedPreview: false);

    internal void ObserveOwnedRecordedEdit(ToolActivityProjection projection, ProviderStreamEvent evt, string workspace,
        bool allowsTruncatedPreview)
    {
        if (evt is not { Kind: ProviderStreamEventKind.ToolCallCompleted, Activity: ActivityKind.FileEdit } ||
            projection.CompletedIndex(evt.ActivityId) is not { } index || (uint)index >= (uint)VisibleActivities.Count ||
            VisibleActivities[index] is not { IsEdit: true } row) return;

        var otherRecordedEditCharacters = _recordedEditCharacters - row.RecordedEditDisplayCharacters;
        // An activity that was admitted as incomplete cannot be promoted to
        // authoritative review by a later completion without fresh authority.
        // Keep that provenance even when an unrelated relabel clears its text.
        if (row.HasAdmittedTruncatedRecordedEdit && !allowsTruncatedPreview)
        {
            if (!row.CanRetainTruncatedRecordedEdit)
            {
                row.ShowRecordedEdit(null);
                _recordedEditCharacters = otherRecordedEditCharacters;
            }
            return;
        }
        var diff = evt is { ToolFailed: false, NativeFileChange: { } edit, ChangedFiles: [var file] } &&
            row.Item is { Lifecycle: TurnActivityLifecycle.Completed, ChangedFiles: [var recorded] } &&
            file == edit.File && file == recorded
                ? (edit.Operation, edit.Patch) switch
                {
                    (ProviderNativeFileOperation.Add, null) when edit is { NewText: { } added, OldText: null } =>
                        RecordedEditDiff.FromWholeFile(workspace, file, added, added: true),
                    (ProviderNativeFileOperation.Delete, null) when edit is { OldText: { } deleted, NewText: null } =>
                        RecordedEditDiff.FromWholeFile(workspace, file, deleted, added: false),
                    (ProviderNativeFileOperation.Edit, null) =>
                        RecordedEditDiff.FromSnippets(workspace, file, edit.OldText, edit.NewText),
                    (ProviderNativeFileOperation.Update, { } hunks) when edit is { OldText: null, NewText: null } =>
                        RecordedEditDiff.FromHunks(workspace, file, edit.MovePath, hunks),
                    _ => null
                } : null;
        if (diff is not null && otherRecordedEditCharacters + diff.Patch.Length > 128 * 1024) diff = null;
        RecordedTruncatedEditPreview? truncated = null;
        if (diff is null && allowsTruncatedPreview && !IsReadOnlyConversation && !Record.IsInherited &&
            evt is { ToolFailed: false, NativeFileChange: { MovePath: null } change, ChangedFiles: [var path],
                ActivityId: { Length: > 0 and <= 512 } activityId } &&
            !string.IsNullOrWhiteSpace(activityId) && !activityId.Any(char.IsControl) &&
            row.Item is { Lifecycle: TurnActivityLifecycle.Completed, Id.Length: > 0, ChangedFiles: [var displayedPath] } &&
            change.File == path && displayedPath == path &&
            VisibleActivities.Count(candidate => candidate.Item.Id == row.Item.Id) == 1)
        {
            if (change is { Operation: ProviderNativeFileOperation.Add, OldText: null, Patch: null, NewText: { } addition })
                truncated = RecordedTruncatedEditPreview.FromText(workspace, path, null, addition, addedFile: true);
            else if (change is { Operation: ProviderNativeFileOperation.Edit, Patch: null })
                truncated = RecordedTruncatedEditPreview.FromText(workspace, path, change.OldText, change.NewText);
            if (truncated is not null && otherRecordedEditCharacters + truncated.DisplayCharacters > 128 * 1024)
                truncated = null;
        }
        // Only in-place edits have one unambiguous path. Never parse paths from patch text.
        var source = diff is not null && evt.NativeFileChange is
            { Operation: ProviderNativeFileOperation.Edit or ProviderNativeFileOperation.Update,
                MovePath: null, File: { } name } ? RecordedEditSource.FromActivity(workspace, name) : null;
        // A terminal replay without fresh captured authority cannot erase or
        // rebind the first incomplete preview while the same file is displayed.
        // A genuine change of row label must not show A's contents under B.
        if (diff is null && row.CanRetainTruncatedRecordedEdit) return;
        row.ShowRecordedEdit(diff, source, truncated, truncated is null ? null : evt.NativeFileChange?.File);
        _recordedEditCharacters = otherRecordedEditCharacters + row.RecordedEditDisplayCharacters;
    }
}

internal sealed record PendingRecordedEditOffer(LiveRecordedEditTarget Target, string LocalRowId, string Root, string Label);

public sealed partial class TurnActivityViewModel
{
    private RecordedEditDiff? _recordedEdit;
    private RecordedTruncatedEditPreview? _truncatedRecordedEdit;
    private string? _truncatedRecordedFile;
    internal bool HasAdmittedTruncatedRecordedEdit { get; private set; }
    internal bool CanRetainTruncatedRecordedEdit => _truncatedRecordedEdit is not null &&
        Item is { Lifecycle: TurnActivityLifecycle.Completed, ChangedFiles: [var current] } &&
        current == _truncatedRecordedFile;
    internal int RecordedEditDisplayCharacters => (_recordedEdit?.Patch.Length ?? 0) +
        (_truncatedRecordedEdit?.DisplayCharacters ?? 0);
    public bool HasTruncatedRecordedEdit => _truncatedRecordedEdit is not null;
    public string? TruncatedRecordedPatch => _truncatedRecordedEdit?.Patch;
    public string? TruncatedRecordedBefore => _truncatedRecordedEdit?.Before;
    public string? TruncatedRecordedAfter => _truncatedRecordedEdit?.After;
    public bool HasTruncatedRecordedBefore => TruncatedRecordedBefore is not null;
    public bool HasTruncatedRecordedAfter => TruncatedRecordedAfter is not null;
    internal PendingRecordedEditOffer? PendingRecordedOffer { get; private set; }
    public bool CanAwaitRecordedEdit => PendingRecordedOffer is not null && Item.Lifecycle == TurnActivityLifecycle.Running;

    internal void SetPendingRecordedOffer(PendingRecordedEditOffer? value)
    {
        var changed = PendingRecordedOffer != value;
        PendingRecordedOffer = value;
        OnPropertyChanged(nameof(CanAwaitRecordedEdit));
        if (changed) NotifyGroupedSettledEditCaption();
    }
    internal RecordedEditSource? RecordedSource { get; private set; }
    public bool CanReviewRecordedEdit => RecordedSource is not null;
    public string? RecordedEditPatch => _recordedEdit?.Patch;
    public bool HasRecordedEdit => _recordedEdit is not null;
    public string RecordedEditLabel => _recordedEdit?.IsWholeFile == true
        ? UiText.IsEnglish ? "Recorded file change" : "记录的文件变更"
        : UiText.IsEnglish ? "Recorded edit (snippets only)" : "记录的编辑（仅片段）";

    internal void ShowRecordedEdit(RecordedEditDiff? value, RecordedEditSource? source = null,
        RecordedTruncatedEditPreview? truncated = null, string? truncatedFile = null)
    {
        if (_recordedEdit == value && _truncatedRecordedEdit == truncated && _truncatedRecordedFile == truncatedFile &&
            RecordedSource == source) return;
        _recordedEdit = value;
        _truncatedRecordedEdit = truncated;
        _truncatedRecordedFile = truncatedFile;
        HasAdmittedTruncatedRecordedEdit |= truncated is not null;
        RecordedSource = value is not null ? source : null;
        OnPropertyChanged(nameof(HasTruncatedRecordedEdit));
        OnPropertyChanged(nameof(TruncatedRecordedPatch));
        OnPropertyChanged(nameof(TruncatedRecordedBefore));
        OnPropertyChanged(nameof(TruncatedRecordedAfter));
        OnPropertyChanged(nameof(HasTruncatedRecordedBefore));
        OnPropertyChanged(nameof(HasTruncatedRecordedAfter));
        OnPropertyChanged(nameof(CanReviewRecordedEdit));
        OnPropertyChanged(nameof(RecordedEditLabel));
        OnPropertyChanged(nameof(RecordedEditPatch));
        OnPropertyChanged(nameof(HasRecordedEdit));
        OnPropertyChanged(nameof(HasDiff));
        OnPropertyChanged(nameof(Added));
        OnPropertyChanged(nameof(Removed));
        NotifyGroupedSettledEditCaption();
    }
}
