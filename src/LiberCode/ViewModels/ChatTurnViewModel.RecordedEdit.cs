using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    // Keep provider-authored snippets out of history, search, citations and file routes.
    // The preview lives only on its own currently mounted activity model.
    private int _recordedEditCharacters;

    internal void ObserveRecordedEdit(ToolActivityProjection projection, ProviderStreamEvent evt, string workspace)
    {
        if (evt is not { Kind: ProviderStreamEventKind.ToolCallCompleted, Activity: ActivityKind.FileEdit } ||
            projection.CompletedIndex(evt.ActivityId) is not { } index || (uint)index >= (uint)VisibleActivities.Count ||
            VisibleActivities[index] is not { IsEdit: true } row) return;

        _recordedEditCharacters -= row.RecordedEditPatch?.Length ?? 0;
        var diff = evt is { ToolFailed: false, NativeFileChange: { Patch: null } edit, ChangedFiles: [var file] } &&
            row.Item is { Lifecycle: TurnActivityLifecycle.Completed, ChangedFiles: [var recorded] } &&
            file == edit.File && file == recorded
                ? RecordedEditDiff.FromSnippets(workspace, file, edit.OldText, edit.NewText) : null;
        if (diff is not null && _recordedEditCharacters + diff.Patch.Length > 128 * 1024) diff = null;
        row.ShowRecordedEdit(diff);
        _recordedEditCharacters += diff?.Patch.Length ?? 0;
    }
}

public sealed partial class TurnActivityViewModel
{
    private RecordedEditDiff? _recordedEdit;
    public string? RecordedEditPatch => _recordedEdit?.Patch;
    public bool HasRecordedEdit => _recordedEdit is not null;
    public string RecordedEditLabel => UiText.IsEnglish ? "Recorded edit (snippets only)" : "记录的编辑（仅片段）";

    internal void ShowRecordedEdit(RecordedEditDiff? value)
    {
        if (_recordedEdit == value) return;
        _recordedEdit = value;
        OnPropertyChanged(nameof(RecordedEditPatch));
        OnPropertyChanged(nameof(HasRecordedEdit));
        OnPropertyChanged(nameof(HasDiff));
        OnPropertyChanged(nameof(Added));
        OnPropertyChanged(nameof(Removed));
    }
}
