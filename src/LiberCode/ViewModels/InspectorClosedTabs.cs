using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private ClosedInspectorHistory? _closedInspectorHistory;
    private string? LocalPanelOwner => CurrentProject is { IsRemote: false, IsArchived: false }
        ? ActiveThread?.ThreadId : null;

    public bool CanReopenClosedInspectorTab => LocalPanelOwner is { } owner &&
        (CanReopenClosedPullRequest || NextClosedPanel(ClosedPanels(), owner, out _) is not null);

    // An exact live PR detail is local view state, not a durable route or URL.
    // The existing persistent history remains limited to Files/Diff/local children.
    private sealed record ClosedPullRequestView(ProjectOption Project, string Owner, long Visit,
        string Checkout, PullRequestItemViewModel Row, InspectorReviewDraftSource Source, string Query, bool Checks);
    private ClosedPullRequestView? _closedPullRequestView;

    // Only this reopening read may restore the exact canonical PR.
    // Normal manual navigation has its existing list-selection policy.
    private sealed record ReopeningPullRequest(ProjectOption Project, string Owner, long Visit, string Checkout,
        string Repository, int Number, string Url, int Request);
    private ReopeningPullRequest? _reopeningPullRequest;

    private bool OwnsReopeningPullRequestScope(ReopeningPullRequest target) =>
        CanOwnClosedPullRequest && ReferenceEquals(CurrentProject, target.Project) &&
        LocalPanelOwner == target.Owner && ComposerDraftVisit == target.Visit &&
        ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, target.Checkout);

    private ReopeningPullRequest? CaptureReopeningPullRequest(int request)
    {
        if (_reopeningPullRequest is not { } target) return null;
        if (!OwnsReopeningPullRequestScope(target))
        {
            _reopeningPullRequest = null;
            return null;
        }
        return _reopeningPullRequest = target with { Request = request };
    }

    private void RetireReopeningPullRequest() => _reopeningPullRequest = null;

    private ClosedPullRequestView? CaptureClosedPullRequestView(InspectorTab tab)
    {
        if (tab.Id != "PR" || !tab.IsSelected || !IsRightPanelOpen || !IsPullRequestTab ||
            !CanOwnClosedPullRequest || LocalPanelOwner is not { } owner || CurrentProject is not { } project ||
            SelectedPullRequest is not { ReviewDraftSource: { } source } row ||
            source.Request != _workspaceRequest || source.ProjectId != project.Id || source.ThreadId != owner ||
            !ProjectWorkspace.PathComparer.Equals(source.Directory, InspectorWorkingDirectory) ||
            !InspectorRecentPullRequests.Any(item => ReferenceEquals(item, row))) return null;
        return new(project, owner, ComposerDraftVisit, InspectorWorkingDirectory, row, source,
            PullRequestQuery, OnlyPassingOrUnknownChecks);
    }

    private bool CanOwnClosedPullRequest =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing && CanWriteMainConversation &&
        PersistentEngine is not null && !_showingOfflinePullRequestList &&
        ActiveThread is { ImportedConversation: null, LocalSideChatParentId: null } thread &&
        thread.ProjectId == CurrentProject?.Id && IsAvailableLocalThread(thread);

    private bool OwnsClosedPullRequest(ClosedPullRequestView closed) =>
        CanOwnClosedPullRequest && ReferenceEquals(_closedPullRequestView, closed) &&
        ReferenceEquals(CurrentProject, closed.Project) && LocalPanelOwner == closed.Owner &&
        ComposerDraftVisit == closed.Visit && ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, closed.Checkout) &&
        !_panelOrder.Contains("PR") && ReferenceEquals(SelectedPullRequest, closed.Row) &&
        ReferenceEquals(closed.Row.ReviewDraftSource, closed.Source) &&
        InspectorRecentPullRequests.Any(row => ReferenceEquals(row, closed.Row));

    private bool CanReopenClosedPullRequest => _closedPullRequestView is { } closed && OwnsClosedPullRequest(closed);

    private void SetClosedPullRequestView(ClosedPullRequestView? closed)
    {
        if (ReferenceEquals(closed, _closedPullRequestView)) return;
        _closedPullRequestView = closed;
        OnPropertyChanged(nameof(CanReopenClosedInspectorTab));
    }

    private async Task<bool> ReopenClosedPullRequestAsync(Func<bool> ownsGesture)
    {
        if (_closedPullRequestView is not { } closed || !OwnsClosedPullRequest(closed)) return false;
        bool StillAvailable() => ownsGesture() && OwnsClosedPullRequest(closed);
        if (!StillAvailable()) return false;
        return await SelectInspectorTabFromUserAsync("PR", stillAvailable: StillAvailable, beforeSelect: () =>
        {
            // Guarded by the normal tab transition immediately before assignment.
            // Its ordinary same-checkout refresh reauthorizes detail actions.
            PullRequestQuery = closed.Query;
            OnlyPassingOrUnknownChecks = closed.Checks;
            SetClosedPullRequestView(null);
            _reopeningPullRequest = new(closed.Project, closed.Owner, closed.Visit, closed.Checkout,
                closed.Source.Repository, closed.Row.Number, closed.Source.Url, 0);
            SelectedPullRequest = null; // No stale detail/action while the exact refresh is pending.
        }) && ActiveRightPanelTab == "PR" && IsRightPanelOpen;
    }

    // A definite rejection only suppresses this child's offer for the current visit.
    // A transient read failure does not suppress it, nor does a later verified close.
    private readonly HashSet<string> _deniedSideHistory = new(StringComparer.Ordinal);

    private ThreadRecord? LocalHistorySide(string owner, string id)
    {
        if (IsStaticPreview || IsOrchestrationClosing || !CanWriteMainConversation || PersistentEngine is null ||
            ActiveThread is not { LocalSideChatParentId: null } parent || parent.ThreadId != owner ||
            parent.ProjectId != CurrentProject?.Id || !IsAvailableLocalThread(parent)) return null;
        var child = Threads.FirstOrDefault(row => row.ThreadId == id);
        return child is { ForkedFrom: null, ImportedConversation: null } && child.LocalSideChatParentId == owner &&
            child.ProjectId == parent.ProjectId && IsAvailableLocalThread(child) ? child : null;
    }

    private bool? ConfirmHistorySide(string owner, ThreadRecord child)
    {
        try { return PersistentEngine?.CanRevealLocalSideChat(owner, child.ProjectId, child.ThreadId); }
        catch (DbException) { return null; }
    }

    private string? NextClosedPanel(ClosedInspectorHistory history, string owner, out string[] open)
    {
        open = _panelOrder.ToArray();
        // Don't let a removed or foreign child hide an older Files/Changes offer.
        // Only check loaded rows here; the actual click must also recheck SQLite.
        while (history.Next(owner, open) is { } id)
        {
            if (id is "Files" or "Diff") return id;
            // An editor temporarily blocks the newest side entry. Never redirect
            // that gesture to an older Diff and flush an unrelated dirty file.
            if (IsInspectorTextEditing) return null;
            if (_deniedSideHistory.Contains(id) || LocalHistorySide(owner, id) is null) open = [.. open, id];
            else if (_viewedAgentId is not null ||
                (SideThread?.ThreadId != id && (!string.IsNullOrEmpty(SideReply) || HasSideApproval || SideLiveTurn is not null)))
                open = [.. open, "Side Thread"];
            else return id;
        }
        return null;
    }

    private ClosedInspectorHistory ClosedPanels(bool refresh = false)
    {
        if (!refresh && _closedInspectorHistory is { } current) return current;
        try
        {
            if (PersistentEngine is { } store)
                return _closedInspectorHistory = store.ReadClosedInspectorHistory();
        }
        catch (DbException error)
        {
            System.Diagnostics.Trace.TraceInformation("Closed inspector history unavailable ({0}).", error.GetType().Name);
        }
        return _closedInspectorHistory ??= ClosedInspectorHistory.Read(null);
    }

    private void UpdateClosedPanels(string owner, string panel, string[]? openBefore = null)
    {
        var history = ClosedPanels();
        if (openBefore is null)
        {
            SetClosedPullRequestView(null);
            _deniedSideHistory.Remove(panel);
        }
        try
        {
            _closedInspectorHistory = PersistentEngine?.UpdateClosedInspectorHistory(owner, panel, openBefore) ??
                (openBefore is null ? history.Close(owner, panel) : history.Consume(owner, openBefore.Append(panel).ToArray()));
        }
        catch (DbException error)
        {
            System.Diagnostics.Trace.TraceInformation("Closed inspector history could not be saved ({0}).", error.GetType().Name);
            _closedInspectorHistory = openBefore is null ? history.Close(owner, panel) : history.Consume(owner, openBefore.Append(panel).ToArray());
        }
        OnPropertyChanged(nameof(CanReopenClosedInspectorTab));
    }

    internal ProjectOption? LocalInspectorShortcutProject =>
        CurrentProject is { IsRemote: false, IsArchived: false } project ? project : null;

    internal bool CanReopenLocalInspectorTabFromShortcut =>
        !IsStaticPreview && !IsOrchestrationClosing && !IsImportedPreview &&
        PersistentEngine is not null && ActiveThread is { ImportedConversation: null } thread &&
        IsAvailableLocalThread(thread) && LocalPanelOwner is { } owner &&
        (CanReopenClosedPullRequest || NextClosedPanel(ClosedPanels(), owner, out _) is not null);

    internal async Task<bool> ReopenLocalInspectorTabFromShortcutAsync(Func<bool> ownsGesture)
    {
        if (!ownsGesture() || !CanReopenLocalInspectorTabFromShortcut ||
            LocalPanelOwner is not { } owner) return false;
        if (CanReopenClosedPullRequest) return await ReopenClosedPullRequestAsync(ownsGesture);
        var visit = ComposerDraftVisit;
        var history = ClosedPanels(refresh: true);
        if (NextClosedPanel(history, owner, out var openBefore) is not { } panel) return false;
        bool StillOwns() => ownsGesture() && !IsOrchestrationClosing && LocalPanelOwner == owner &&
            visit == ComposerDraftVisit && ReferenceEquals(history, _closedInspectorHistory);
        if (!StillOwns()) return false;

        var tab = panel;
        ThreadRecord? side = null;
        if (panel is not ("Files" or "Diff"))
        {
            // A dirty file blocks a side entry in NextClosedPanel. The queued
            // press reaches it only once an earlier Files→Diff save succeeded.
            if (IsInspectorTextEditing || LocalHistorySide(owner, panel) is not { } child) return false;
            side = child;
            tab = "Side Thread";
        }

        bool StillAvailable()
        {
            if (!StillOwns()) return false;
            if (side is null) return true;
            if (IsInspectorTextEditing || _viewedAgentId is not null ||
                (SideThread?.ThreadId != panel && (!string.IsNullOrEmpty(SideReply) || HasSideApproval || SideLiveTurn is not null)) ||
                !ReferenceEquals(LocalHistorySide(owner, panel), side)) return false;
            var authorized = ConfirmHistorySide(owner, side);
            if (authorized == false && _deniedSideHistory.Add(panel))
                OnPropertyChanged(nameof(CanReopenClosedInspectorTab));
            // A denial retires this offer for the visit, never authorizes a different panel on this press.
            return authorized == true;
        }
        if (!await SelectInspectorTabFromUserAsync(tab, stillAvailable: StillAvailable,
                beforeSelect: side is null ? null : SelectVerifiedSide) ||
            !StillOwns() || ActiveRightPanelTab != tab || !IsRightPanelOpen ||
            (side is not null && SideThread?.ThreadId != panel)) return false;
        UpdateClosedPanels(owner, panel, openBefore);
        return true;

        void SelectVerifiedSide()
        {
            // The final stillAvailable check has just authorized the exact
            // local child, without any yield before this assignment.
            if (side is not null && SideThread?.ThreadId != panel) SelectSideThread(side);
        }
    }

    [RelayCommand]
    internal async Task ReopenClosedInspectorTabAsync()
    {
        if (LocalPanelOwner is not { } owner) return;
        if (CanReopenClosedPullRequest)
        {
            await ReopenClosedPullRequestAsync(() => true);
            return;
        }
        var history = ClosedPanels(refresh: true);
        if (NextClosedPanel(history, owner, out var openBefore) is not { } panel)
        {
            OnPropertyChanged(nameof(CanReopenClosedInspectorTab));
            return;
        }
        var tab = panel;
        if (panel is not ("Files" or "Diff"))
        {
            if (LocalHistorySide(owner, panel) is not { } child) return;
            var authorized = ConfirmHistorySide(owner, child);
            if (authorized != true)
            {
                if (authorized == false)
                {
                    _deniedSideHistory.Add(panel);
                    OnPropertyChanged(nameof(CanReopenClosedInspectorTab));
                }
                // Never open a different, older panel on the denied click.
                return;
            }
            // Re-selecting the same child would clear its unsent reply.
            if (SideThread?.ThreadId != panel) SelectSideThread(child);
            tab = "Side Thread";
        }
        // The normal tab switch flushes an edited file and validates editor ownership.
        // Keep the offer if the save fails, selection changes, or a later close replaces it.
        await SelectInspectorTabFromUserAsync(tab);
        if (LocalPanelOwner == owner && ActiveRightPanelTab == tab && IsRightPanelOpen &&
            (tab == panel || SideThread?.ThreadId == panel) &&
            ReferenceEquals(history, _closedInspectorHistory))
            UpdateClosedPanels(owner, panel, openBefore);
    }
}
