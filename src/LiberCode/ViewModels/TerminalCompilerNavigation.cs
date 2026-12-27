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

    internal static async Task<(TerminalCompilerLink Link, string Path)?> ResolveTerminalCompilerFileAsync(
        TerminalCompilerLink link, string checkout, Func<bool> stillOwns, CancellationToken token, bool verifyOffDispatcher = false)
    {
        string[] roots = [checkout];
        for (TerminalCompilerLink? candidate = link; candidate is not null && stillOwns(); candidate = candidate.Fallback)
        {
            if (WorkspaceFilePreviewRoute.Resolve(candidate.Path, checkout, roots) is not
                { Kind: WorkspaceFilePreviewKind.File, Path: { } resolved }) return null;
            // The verifier supplies a filesystem identity, not a path to navigate.
            var identity = verifyOffDispatcher
                ? await Task.Run(() => WorkspaceFilePreviewRoute.VerifyRegularFileAsync(resolved, checkout, roots, token), token)
                : await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(resolved, checkout, roots, token);
            if (identity is not null && stillOwns()) return (candidate, resolved);
        }
        return null;
    }

    // null = retired/unavailable, false = current regular-file verification
    // returned no target, true = verified target handed to the inspector.
    // Standalone canvas visits may cancel their own verification independently.
    internal async Task<bool?> OpenTerminalCompilerLocationAsync(TerminalTab terminal, TerminalCompilerLink link,
        Func<bool> canvasStillOwnsTab, CancellationToken standaloneGesture = default)
    {
        if (standaloneGesture.CanBeCanceled != link.IsStandaloneRelativeFile ||
            IsStaticPreview || terminal is not { InteractiveRoute: { ThreadId.Length: > 0, Host: null } owner,
            LifecycleRoute: null, RemoteHost: null } || ActiveThread is not { } source ||
            !Path.IsPathFullyQualified(owner.Checkout) ||
            Path.IsPathRooted(link.Path) && (!Path.IsPathFullyQualified(link.Path) ||
                (OperatingSystem.IsWindows() ? link.Path.Length < 3 || link.Path[1] != ':'
                    : !link.IsPythonTraceback && !link.IsNodeEsmFrame && !link.IsUnixQuotedEnoent))) return null;
        using var combined = standaloneGesture.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token, standaloneGesture) : null;
        var token = combined?.Token ?? _hostLifetime.Token;
        var generation = _composerDraftVisit;
        var navigation = _inspectorOpenFileRequest;
        var click = ++_terminalCompilerNavigation;
        bool OwnerRemains() => click == _terminalCompilerNavigation && canvasStillOwnsTab() && !_hostLifetime.IsCancellationRequested &&
            !standaloneGesture.IsCancellationRequested &&
            _composerDraftVisit == generation && ActiveThread?.ThreadId == source.ThreadId &&
            CurrentProject is { IsArchived: false, IsRemote: false } &&
            terminal.InteractiveRoute == owner && Terminals.Contains(terminal) &&
            (ReferenceEquals(ActiveTerminal, terminal) || ReferenceEquals(SecondaryTerminal, terminal)) &&
            owner.Matches(CurrentInteractiveTerminalRoute());
        if (!OwnerRemains()) return null;
        try
        {
            bool CanResolve() => navigation == _inspectorOpenFileRequest && OwnerRemains();
            // A standalone gesture never performs file verification inside
            // the pointer handler: selection/capture changes can finish first.
            if (link.IsStandaloneRelativeFile) await Task.Yield();
            if (!CanResolve()) return null;
            var result = await ResolveTerminalCompilerFileAsync(link, owner.Checkout, CanResolve, token,
                verifyOffDispatcher: link.IsStandaloneRelativeFile);
            if (!CanResolve()) return null;
            if (result is not { } target) return false;
            await OpenFileInRightPanelCoreAsync(new InlineFileReference(Path.GetFileName(target.Path), target.Path,
                target.Link.Line?.ToString(CultureInfo.InvariantCulture), "", "", target.Link.Column), OwnerRemains);
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        { AppDiagnostics.Event("terminal.compiler_location_unavailable"); }
        return null;
    }
}
