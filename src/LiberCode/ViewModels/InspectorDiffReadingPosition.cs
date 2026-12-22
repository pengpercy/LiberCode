using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal readonly record struct DiffReadingScope(string Conversation, string Directory);

    internal readonly record struct DiffReadingMemoryScope(DiffReadingScope Route, string? Comparison);
    private int _diffReadingPublishedRequest = -1;

    internal readonly record struct DiffReadingAnchor(string Path, string Number, string Marker, double Top);
    internal readonly record struct DiffReadingPosition(double Offset, DiffReadingAnchor? Anchor);

    // Local to the window, retained across remounts of the same inspector only.
    private readonly Dictionary<DiffReadingMemoryScope, DiffReadingPosition> _diffReadingPositions = new();

    internal DiffReadingScope? CurrentDiffReadingScope =>
        IsRightPanelOpen && IsDiffTab && CurrentProject?.IsRemote != true && ComposerContextId is { } conversation
            ? new(conversation, InspectorWorkingDirectory)
            : null;

    internal bool HasCurrentDiffReadingRows =>
        !IsDiffLoading && InspectorDiffFiles.Count != 0 && (IsStaticPreview || _diffRowsRequest == _workspaceRequest);

    internal int? CurrentDiffReadingMemoryFrame => HasCurrentDiffReadingRows &&
        (IsStaticPreview || _diffReadingPublishedRequest == _workspaceRequest) ? _workspaceRequest : null;

    internal DiffReadingMemoryScope? CurrentDiffReadingMemoryScope =>
        CurrentDiffReadingMemoryFrame is not null ? ProjectedDiffReadingScope : null;

    internal DiffReadingMemoryScope? CurrentProvisionalDiffReadingScope =>
        CurrentDiffReadingMemoryFrame is null && CurrentDiffBodyFrameRequest is not null ? ProjectedDiffReadingScope : null;

    private DiffReadingMemoryScope? ProjectedDiffReadingScope => CurrentDiffReadingScope is { } route
        ? IsStaticPreview ? new(route, null)
            : _diffProjectionScope is { } projection && projection.Conversation == route.Conversation &&
                ProjectWorkspace.PathComparer.Equals(projection.Directory, route.Directory)
                ? new(route, projection.CompareRef) : null
        : null;

    private sealed record DiffReveal(DiffReadingScope Scope, long Visit, int Navigation, int Request, string Path, string? Addition);
    private DiffReveal? _deferredDiffReveal;

    // Survive an unmounted inspector and the tracked-only projection, but never
    // cross a newer navigation, refresh, comparison base or conversation visit.
    private DiffReveal? CurrentDeferredDiffReveal => _deferredDiffReveal is { } pending &&
        pending.Request == _workspaceRequest && pending.Navigation == _inspectorOpenFileRequest &&
        pending.Visit == ComposerDraftVisit && pending.Scope == CurrentDiffReadingScope &&
        !IsOrchestrationClosing && !IsImportedPreview ? pending : null;

    internal string? DeferredDiffPath => CurrentDeferredDiffReveal is { } pending &&
        DiffEntryStillCurrent() && !IsDiffLoading ? pending.Path : null;

    internal (object Receipt, string Number)? DeferredDiffAddition =>
        CurrentDeferredDiffReveal is { Addition: { } number } pending && DiffEntryStillCurrent() && !IsDiffLoading
            ? (pending, number) : null;

    private static string? SingleAddedDiffLine(string? range)
    {
        if (range is not { Length: >= 2 and <= 10 } || range[0] != 'L' ||
            !int.TryParse(range.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                out var line) || line <= 0)
            return null;
        return line.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    internal bool CancelDeferredDiffReveal()
    {
        var owned = CurrentDeferredDiffReveal is not null;
        _deferredDiffReveal = null;
        return owned;
    }

    internal DiffReadingPosition GetDiffReadingPosition(DiffReadingMemoryScope scope) => _diffReadingPositions.GetValueOrDefault(scope);

    internal void SetDiffReadingPosition(DiffReadingMemoryScope scope, double offset, DiffReadingAnchor? anchor)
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
