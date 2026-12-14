using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal ThreadRecord? ResolveNativeThreadLink(ChatTurnViewModel source, NativeThreadLink link)
    {
        if (IsStaticPreview || !CanWriteMainConversation || source.IsReadOnlyConversation || source.IsLive ||
            ActiveThread is not { } owner || !ActiveTurns.Contains(source) || !IsAvailableLocalThread(owner))
            return null;

        // ActiveTurns can still refer to a removed conversation while the
        // workspace projection updates. Recheck its loaded identity each time.
        if (link.Hosted && (Threads.FirstOrDefault(row => row.ThreadId == owner.ThreadId) is not { } loaded ||
            loaded.ProjectId != owner.ProjectId || loaded.LocalSideChatParentId != owner.LocalSideChatParentId ||
            !IsAvailableLocalThread(loaded) || !loaded.Turns.Any(turn => turn.TurnId == source.Record.TurnId &&
                turn.AssistantMarkdown == source.Record.AssistantMarkdown))) return null;

        foreach (var id in NativeThreadLinks.LocalCandidates(link))
        {
            // Never load a record remembered from another database or guess by
            // globally unique ID. An existing but inaccessible literal also
            // blocks reinterpreting that same link as the decoded ID.
            var thread = Threads.FirstOrDefault(candidate => candidate.ThreadId == id);
            if (thread is null) continue;
            if (!IsAvailableLocalThread(thread)) return null;
            if (thread.LocalSideChatParentId is { } parent &&
                (link.Environment != "local" || parent != owner.ThreadId || owner.LocalSideChatParentId is not null ||
                 thread.ProjectId != owner.ProjectId || thread.ForkedFrom is not null || PersistentEngine is null))
                return null;
            return thread;
        }
        return null;
    }

    internal void OpenNativeThreadLink(ChatTurnViewModel source, NativeThreadLink link)
    {
        if (ResolveNativeThreadLink(source, link) is not { } target) return;
        if (target.LocalSideChatParentId is not { } parent)
        {
            // A draft flush may outlive the transcript or its loaded destination.
            _ = SelectThreadAfterDraftAsync(target, fromSidebar: false, stillAvailable: () =>
                ResolveNativeThreadLink(source, link) is { LocalSideChatParentId: null } current &&
                current.ThreadId == target.ThreadId && current.ProjectId == target.ProjectId);
            return;
        }

        // A side reference names a conversation, not a turn. Recheck the stored
        // relationship on click, never infer it from a label, URL or ordinary fork.
        if (PersistentEngine is not { } store || CurrentProject is not { IsArchived: false, IsRemote: false } project ||
            project.Id != target.ProjectId || IsInspectorTextEditing || _viewedAgentId is not null)
            return;
        var changingSide = SideThread?.ThreadId != target.ThreadId;
        if (changingSide && (!string.IsNullOrEmpty(SideReply) || HasSideApproval || SideLiveTurn is not null)) return;
        try
        {
            if (!store.CanRevealLocalSideChat(parent, target.ProjectId, target.ThreadId)) return;
        }
        catch (DbException) { return; }

        var enteringSide = changingSide || !IsRightPanelOpen || !IsSideThreadTab;
        if (changingSide) SelectSideThread(target);
        var opening = SelectInspectorTabFromUserAsync("Side Thread");
        // This route has already refused an owned file edit. If opening ever
        // needs an asynchronous decision, do not steal focus when it finishes.
        if (enteringSide && opening.IsCompletedSuccessfully && opening.Result &&
            CaptureSideReplyFocusOwner() is { } owner && owner.Child == target.ThreadId)
            OwnedSideReplyFocusRequested?.Invoke(owner);
    }

    internal readonly record struct SideReplyFocusOwner(string Parent, string Child, string Project, long Visit);
    internal event Action<SideReplyFocusOwner>? OwnedSideReplyFocusRequested;

    internal SideReplyFocusOwner? CaptureSideReplyFocusOwner()
    {
        if (!IsRightPanelOpen || !IsSideThreadTab || IsOrchestrationClosing || PersistentEngine is null ||
            !TryGetSideReplyScope(out var parent, out var child) ||
            parent.LocalSideChatParentId is not null || child.LocalSideChatParentId != parent.ThreadId ||
            child.ForkedFrom is not null || child.ImportedConversation is not null || child.IsSettled ||
            parent.ProjectId != child.ProjectId || !IsAvailableLocalThread(parent) || !IsAvailableLocalThread(child))
            return null;
        return new(parent.ThreadId, child.ThreadId, parent.ProjectId, ComposerDraftVisit);
    }

    internal bool OwnsDurableSideReplyFocus(SideReplyFocusOwner owner)
    {
        if (CaptureSideReplyFocusOwner() != owner || PersistentEngine is not { } store) return false;
        try { return store.CanRevealLocalSideChat(owner.Parent, owner.Project, owner.Child); }
        catch (DbException) { return false; }
    }

    internal string? DraftThreadReference(ThreadRecord source)
    {
        if (IsStaticPreview || IsOrchestrationClosing || !CanWriteMainConversation || _creatingThread ||
            _viewedAgentId is not null || IsActiveThreadSettling || IsActiveThreadStopping ||
            IsAttachmentImporting || IsBrowsingComposerHistory || IsEditingQueuedPrompt || IsComposerMediaActive ||
            IsSavingCurrentComposerQueue || HasProviderQuestion || HasPendingPreviewAction || IsSettingsOpen ||
            IsOverlayOpen || IsModelPickerOpen || CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            project.Id != source.ProjectId || source.LocalSideChatParentId is not null ||
            Threads.FirstOrDefault(thread => thread.ThreadId == source.ThreadId) is not { } current ||
            current.ProjectId != project.Id || current.LocalSideChatParentId is not null ||
            !IsOrderableInCurrentShelf(current) || !IsAvailableLocalThread(current)) return null;
        if (ActiveThread is { } target)
        {
            if (target.ThreadId == current.ThreadId || target.LocalSideChatParentId is not null ||
                target.IsSettled || !IsAvailableLocalThread(target)) return null;
        }
        else if (!IsNamedProjectDraft) return null;
        return NativeThreadLinks.FormatLocal(current.ThreadId, current.Title);
    }

    private bool IsAvailableLocalThread(ThreadRecord thread) =>
        !_archivedThreads.Contains(thread.ThreadId) && !IsHiddenBySidebarTags(thread.ThreadId) &&
        _delegations.FindByChild(thread.ThreadId) is null &&
        Projects.Any(project => project.Id == thread.ProjectId && !project.IsRemote && !project.IsArchived);
}
