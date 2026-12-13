using Avalonia.Input;
using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private static readonly DataFormat<string> DraftGrantFormat =
        DataFormat.CreateStringApplicationFormat("libercode-session-draft-grant");
    internal Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>>? SessionDragTransport { get; set; }

    private sealed record DraftPress(MainWindowViewModel Owner, long Visit, string? Context, string Source)
    {
        internal bool Matches(MainWindowViewModel? workspace, string source) =>
            ReferenceEquals(workspace, Owner) && Source == source &&
            Visit == Owner.ComposerDraftVisit && Context == Owner.ComposerContextId;
    }
    private sealed record RowDrag(DraftPress Press, string? Token);
    private DraftPress? _draftPress;
    private RowDrag? _rowDrag;

    // Null means an unreadable transfer, not an ordinary text/file drop.
    internal static bool? HasSessionData(IDataTransfer data)
    {
        try { return data.Formats.Contains(SessionDrag) || data.Formats.Contains(DraftGrantFormat); }
        catch (Exception error) when (IsTransferError(error)) { return null; }
    }

    private static bool IsTransferError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or InvalidCastException or FormatException or OperationCanceledException or
            NotSupportedException or System.Runtime.InteropServices.ExternalException;

    // A row and the Composer share one receipt. Reordering does not require a
    // draft, but a granted payload must not be downgraded to a session ID.
    internal ThreadRecord? ResolveRowDrop(IDataTransfer data, bool consume, MainWindowViewModel? draftOwner = null)
    {
        if (_rowDrag is not { } drag || _dragging is not { } source ||
            draftOwner is not null && drag.Token is null) return null;
        try
        {
            var formats = data.Formats.Take(3).ToArray();
            if (formats.Length != (drag.Token is null ? 1 : 2) || !formats.Contains(SessionDrag) ||
                drag.Token is not null && (!formats.Contains(DraftGrantFormat) || data.TryGetValue(DraftGrantFormat) != drag.Token) ||
                data.TryGetValue(SessionDrag) != drag.Press.Source) return null;
        }
        catch (Exception error) when (IsTransferError(error)) { return null; }

        // Platform reads can re-enter the UI. Recheck ownership before consuming.
        if (!ReferenceEquals(_rowDrag, drag) || !ReferenceEquals(Workspace, drag.Press.Owner) ||
            source.ThreadId != drag.Press.Source ||
            draftOwner is not null && !drag.Press.Matches(draftOwner, source.ThreadId)) return null;
        if (consume) _rowDrag = null;
        return source;
    }
}
