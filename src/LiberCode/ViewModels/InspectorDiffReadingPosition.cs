namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal readonly record struct DiffReadingScope(string Conversation, string Directory);

    // Local to the window, retained across remounts of the same inspector only.
    private readonly Dictionary<DiffReadingScope, double> _diffReadingPositions = new();

    internal DiffReadingScope? CurrentDiffReadingScope =>
        IsRightPanelOpen && IsDiffTab && CurrentProject?.IsRemote != true && ComposerContextId is { } conversation
            ? new(conversation, InspectorWorkingDirectory)
            : null;

    internal bool HasCurrentDiffReadingRows =>
        !IsDiffLoading && InspectorDiffFiles.Count != 0 && (IsStaticPreview || _diffRowsRequest == _workspaceRequest);

    internal double DiffReadingOffset(DiffReadingScope scope) => _diffReadingPositions.GetValueOrDefault(scope);

    internal void SetDiffReadingOffset(DiffReadingScope scope, double offset)
    {
        if (!double.IsFinite(offset) || offset < 0) return;
        if (offset == 0)
        {
            _diffReadingPositions.Remove(scope);
            return;
        }
        const int capacity = 64;
        if (_diffReadingPositions.Count == capacity && !_diffReadingPositions.ContainsKey(scope))
            _diffReadingPositions.Remove(_diffReadingPositions.Keys.First());
        _diffReadingPositions[scope] = offset;
    }
}
