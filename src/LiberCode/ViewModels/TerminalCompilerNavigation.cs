using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Preview;
using LiberCode.Core.Terminal;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private int _terminalCompilerNavigation;

    // A hover is only a hint. Restrict it to the current local drawer and
    // relative compiler spans. The click path below always checks independently.
    internal ProjectOption? CompilerHoverProject(TerminalTab tab, long visit) =>
        !IsStaticPreview && IsTerminalOpen && !_hostLifetime.IsCancellationRequested && visit == _composerDraftVisit &&
        CurrentProject is { IsArchived: false, IsRemote: false, Location.Length: > 0 } project &&
        ActiveThread is { } thread && !_archivedThreads.Contains(thread.ThreadId) && _delegations.FindByChild(thread.ThreadId) is null &&
        tab is { InteractiveRoute: { ThreadId.Length: > 0, Host: null } owner, LifecycleRoute: null, RemoteHost: null } &&
        Path.IsPathFullyQualified(owner.Checkout) && owner.Matches(CurrentInteractiveTerminalRoute()) &&
        Terminals.Contains(tab) && (ReferenceEquals(ActiveTerminal, tab) || ReferenceEquals(SecondaryTerminal, tab))
            ? project : null;

    internal async Task OpenTerminalCompilerLocationAsync(TerminalTab terminal, TerminalCompilerLink link, Func<bool> canvasStillOwnsTab)
    {
        if (IsStaticPreview || terminal is not { InteractiveRoute: { ThreadId.Length: > 0, Host: null } owner,
            LifecycleRoute: null, RemoteHost: null } || ActiveThread is not { } source ||
            !Path.IsPathFullyQualified(owner.Checkout) ||
            Path.IsPathRooted(link.Path) && (!Path.IsPathFullyQualified(link.Path) ||
                (OperatingSystem.IsWindows() ? link.Path.Length < 3 || link.Path[1] != ':'
                    : !link.IsPythonTraceback && !link.IsNodeEsmFrame))) return;
        var generation = _composerDraftVisit;
        var navigation = _inspectorOpenFileRequest;
        var click = ++_terminalCompilerNavigation;
        bool OwnerRemains() => click == _terminalCompilerNavigation && canvasStillOwnsTab() && !_hostLifetime.IsCancellationRequested &&
            _composerDraftVisit == generation && ActiveThread?.ThreadId == source.ThreadId &&
            CurrentProject is { IsArchived: false, IsRemote: false } &&
            terminal.InteractiveRoute == owner && Terminals.Contains(terminal) &&
            (ReferenceEquals(ActiveTerminal, terminal) || ReferenceEquals(SecondaryTerminal, terminal)) &&
            owner.Matches(CurrentInteractiveTerminalRoute());
        if (!OwnerRemains()) return;
        try
        {
            var route = WorkspaceFilePreviewRoute.Resolve(link.Path, owner.Checkout, [owner.Checkout]);
            if (route is not { Kind: WorkspaceFilePreviewKind.File, Path: { } resolved }) return;
            // The verifier supplies a filesystem identity, not a path to navigate.
            var identity = await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(
                resolved, owner.Checkout, [owner.Checkout], _hostLifetime.Token);
            if (identity is null || navigation != _inspectorOpenFileRequest || !OwnerRemains()) return;
            await OpenFileInRightPanelCoreAsync(new InlineFileReference(Path.GetFileName(resolved), resolved,
                link.Line?.ToString(CultureInfo.InvariantCulture), "", "", link.Column), OwnerRemains);
        }
        catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        { AppDiagnostics.Event("terminal.compiler_location_unavailable"); }
    }
}
