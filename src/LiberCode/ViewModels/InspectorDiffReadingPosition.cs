namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal readonly record struct DiffReadingScope(string Conversation, string Directory);

    internal readonly record struct DiffReadingAnchor(string Path, string Number, string Marker, double Top);
    internal readonly record struct DiffReadingPosition(double Offset, DiffReadingAnchor? Anchor);

    // Local to the window, retained across remounts of the same inspector only.
    private readonly Dictionary<DiffReadingScope, DiffReadingPosition> _diffReadingPositions = new();

    internal DiffReadingScope? CurrentDiffReadingScope =>
        IsRightPanelOpen && IsDiffTab && CurrentProject?.IsRemote != true && ComposerContextId is { } conversation
            ? new(conversation, InspectorWorkingDirectory)
            : null;

    internal bool HasCurrentDiffReadingRows =>
        !IsDiffLoading && InspectorDiffFiles.Count != 0 && (IsStaticPreview || _diffRowsRequest == _workspaceRequest);

    internal DiffReadingPosition GetDiffReadingPosition(DiffReadingScope scope) => _diffReadingPositions.GetValueOrDefault(scope);

    internal void SetDiffReadingPosition(DiffReadingScope scope, double offset, DiffReadingAnchor? anchor)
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
        _diffReadingPositions[scope] = new(offset, anchor);
    }
}
