using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    // Keep provider-authored text out of history, search, citations and file routes.
    // The preview lives only on its own currently mounted activity model.
    private int _recordedEditCharacters;

    internal void ObserveRecordedEdit(ToolActivityProjection projection, ProviderStreamEvent evt, string workspace)
    {
        if (evt is not { Kind: ProviderStreamEventKind.ToolCallCompleted, Activity: ActivityKind.FileEdit } ||
            projection.CompletedIndex(evt.ActivityId) is not { } index || (uint)index >= (uint)VisibleActivities.Count ||
            VisibleActivities[index] is not { IsEdit: true } row) return;

        _recordedEditCharacters -= row.RecordedEditPatch?.Length ?? 0;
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
        if (diff is not null && _recordedEditCharacters + diff.Patch.Length > 128 * 1024) diff = null;
        // Only in-place edits have one unambiguous path. Never parse paths from patch text.
        var source = diff is not null && evt.NativeFileChange is
            { Operation: ProviderNativeFileOperation.Edit or ProviderNativeFileOperation.Update,
                MovePath: null, File: { } name } ? RecordedEditSource.FromActivity(workspace, name) : null;
        row.ShowRecordedEdit(diff, source);
        _recordedEditCharacters += diff?.Patch.Length ?? 0;
    }
}

public sealed partial class TurnActivityViewModel
{
    private RecordedEditDiff? _recordedEdit;
    internal RecordedEditSource? RecordedSource { get; private set; }
    public bool CanReviewRecordedEdit => RecordedSource is not null;
    public string? RecordedEditPatch => _recordedEdit?.Patch;
    public bool HasRecordedEdit => _recordedEdit is not null;
    public string RecordedEditLabel => _recordedEdit?.IsWholeFile == true
        ? UiText.IsEnglish ? "Recorded file change" : "记录的文件变更"
        : UiText.IsEnglish ? "Recorded edit (snippets only)" : "记录的编辑（仅片段）";

    internal void ShowRecordedEdit(RecordedEditDiff? value, RecordedEditSource? source = null)
    {
        if (_recordedEdit == value) return;
        _recordedEdit = value;
        RecordedSource = source;
        OnPropertyChanged(nameof(CanReviewRecordedEdit));
        OnPropertyChanged(nameof(RecordedEditLabel));
        OnPropertyChanged(nameof(RecordedEditPatch));
        OnPropertyChanged(nameof(HasRecordedEdit));
        OnPropertyChanged(nameof(HasDiff));
        OnPropertyChanged(nameof(Added));
        OnPropertyChanged(nameof(Removed));
    }
}
