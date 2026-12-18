using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private ClosedInspectorHistory? _closedInspectorHistory;
    private string? LocalPanelOwner => CurrentProject is { IsRemote: false, IsArchived: false }
        ? ActiveThread?.ThreadId : null;

    public bool CanReopenClosedInspectorTab => LocalPanelOwner is { } owner &&
        NextClosedPanel(ClosedPanels(), owner, out _) is not null;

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
        if (openBefore is null) _deniedSideHistory.Remove(panel);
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
        NextClosedPanel(ClosedPanels(), owner, out _) is not null;

    internal async Task<bool> ReopenLocalInspectorTabFromShortcutAsync(Func<bool> ownsGesture)
    {
        if (!ownsGesture() || !CanReopenLocalInspectorTabFromShortcut ||
            LocalPanelOwner is not { } owner) return false;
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
