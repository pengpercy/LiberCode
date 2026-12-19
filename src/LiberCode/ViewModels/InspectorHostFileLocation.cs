using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal (IReadOnlyList<HostFileLocationPart> Parts, Func<bool> Current)? CaptureInspectorHostFileLocation()
    {
        if (IsOrchestrationClosing || !InspectorSourceViewportReady || CaptureInspectorCopyScope() is not { } scope)
            return null;
        var parts = HostFileLocation.Describe(scope.Path);
        return parts.Count == 0 ? null : (parts,
            () => !IsOrchestrationClosing && InspectorSourceViewportReady && OwnsInspectorSource(scope));
    }
}
