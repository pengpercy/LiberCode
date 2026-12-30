using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal IEnumerable<ThreadRecord> PaletteThreads()
    {
        var local = Projects.Where(project => !project.IsArchived && !project.IsRemote)
            .Select(project => project.Id).ToHashSet(StringComparer.Ordinal);
        return Threads.Where(thread => local.Contains(thread.ProjectId) && IsInSidebarSearchScope(thread));
    }

    internal bool AllowsPaletteJoinedTitleDisplayOrder(ThreadRecord thread) =>
        thread.ProjectId != ScratchProjectId && thread is { InteractionMode: InteractionMode.Default,
            Status: ThreadStatus.Idle or ThreadStatus.Completed, ForkedFrom: null, IsPinned: false, IsSettled: false } &&
        !IsSnoozed(thread) && ReferenceEquals(UniqueThreadVisitOwner(thread.ThreadId), thread) &&
        LocalThreadVisit(thread) is not null && !_delegations.ListByParent(thread.ThreadId).Any(task => task.IsActive);

    // Only an exact current ordinary local owner can participate in the
    // initial displayed title-order adjustment; null is a hard barrier.
    internal bool? PaletteUntouchedAutomationDisplayOwner(ThreadRecord thread) =>
        thread.ProjectId != ScratchProjectId && thread is { InteractionMode: InteractionMode.Default,
            Status: ThreadStatus.Idle or ThreadStatus.Completed, ForkedFrom: null } &&
        !IsSnoozed(thread) && ReferenceEquals(UniqueThreadVisitOwner(thread.ThreadId), thread) &&
        LocalThreadVisit(thread) is not null && !_delegations.ListByParent(thread.ThreadId).Any(task => task.IsActive)
            ? ThreadSearchQuery.IsUntouchedAutomation(thread) : null;

    internal string PaletteBranchTerm(ThreadRecord thread)
    {
        var name = _threadUiStates.GetValueOrDefault(thread.ThreadId)?.Branch ?? "";
        const string prefix = "refs/heads/";
        return name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..] : name;
    }

    internal ThreadRecord? FindPaletteThread(string id) =>
        PaletteThreads().FirstOrDefault(record => record.ThreadId == id);

    internal IReadOnlyList<PaletteThreadPick> PaletteThreadPicks()
    {
        try { return PersistentEngine?.ReadPaletteThreadPicks(DateTimeOffset.UtcNow) ?? []; }
        catch (System.Data.Common.DbException) { return []; }
    }

    internal IReadOnlyList<ThreadRecord> PaletteRecentThreads(IReadOnlyList<PaletteThreadPick> picks, DateTimeOffset now)
    {
        // Reuse only existing local scope and persisted activity/open receipts.
        // Ordinary sidebar visits do not create a new receipt here.
        var local = Projects.GroupBy(project => project.Id, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).Select(group => group.Single())
            .Where(project => !project.IsArchived && !project.IsRemote)
            .Select(project => project.Id).ToHashSet(StringComparer.Ordinal);
        var opened = picks.Where(pick => pick.At <= now).GroupBy(pick => pick.ThreadId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Max(pick => pick.At), StringComparer.Ordinal);
        var activeId = ActiveThread?.ThreadId;
        return PaletteThreads().Where(thread => thread.ThreadId != activeId &&
                thread is { LocalSideChatParentId: null, ImportedConversation: null } && local.Contains(thread.ProjectId))
            .Select(thread =>
            {
                var activity = PaletteProjectResultTimestamp(thread);
                var open = opened.GetValueOrDefault(thread.ThreadId);
                return (Thread: thread, Used: open > activity ? open : activity);
            })
            .OrderByDescending(row => row.Used)
            .ThenByDescending(row => row.Thread.ThreadId, StringComparer.Ordinal)
            .Take(12).Select(row => row.Thread).ToArray();
    }

    private bool OwnsPaletteRecentThread(ThreadRecord thread, ProjectOption? owner) =>
        owner is { IsArchived: false, IsRemote: false } && owner.Id == thread.ProjectId &&
        thread is { LocalSideChatParentId: null, ImportedConversation: null } &&
        Projects.Contains(owner) && Projects.Count(project => project.Id == owner.Id) == 1;

    internal bool IsPaletteRecentThreadCurrent(ThreadRecord thread, ProjectOption? owner) =>
        ActiveThread?.ThreadId != thread.ThreadId && ReferenceEquals(FindPaletteThread(thread.ThreadId), thread) &&
        OwnsPaletteRecentThread(thread, owner);

    internal Task<bool> OpenPaletteRecentThreadAsync(ThreadRecord thread, ProjectOption? owner) =>
        IsPaletteRecentThreadCurrent(thread, owner) ? OpenPaletteDestinationAsync(thread.ThreadId, thread,
            eligible: current => OwnsPaletteRecentThread(current, owner)) : Task.FromResult(false);

    internal bool HasSwitchablePaletteThreads() => PaletteThreads().Any(t => t.ProjectId != ScratchProjectId);

    internal bool IsPaletteProject(ProjectOption project) =>
        !project.IsArchived && !project.IsRemote && Projects.Contains(project) && NewThreadProjectOptions.Contains(project);

    internal Task<bool> OpenPaletteProjectThreadAsync(ProjectOption project, ThreadRecord thread) =>
        OpenPaletteDestinationAsync(thread.ThreadId, thread, project);

    internal async Task OpenPaletteProjectResultAsync(ProjectOption project)
    {
        if (!OwnsPaletteProjectCheckout(project)) return;
        var thread = PaletteThreads().Where(current => IsPaletteProjectResultThread(current, project))
            .OrderByDescending(PaletteProjectResultTimestamp)
            .ThenByDescending(current => current.ThreadId, StringComparer.Ordinal).FirstOrDefault();
        if (thread is null)
        {
            OpenPaletteDraft(project);
            return;
        }

        // A click owns one exact listed destination. If its checkout, scope or
        // lifecycle changes during the guarded draft flush, do not substitute.
        await OpenPaletteDestinationAsync(thread.ThreadId, thread, project,
            current => OwnsPaletteProjectCheckout(project) && IsPaletteProjectResultThread(current, project));
    }

    private bool OwnsPaletteProjectCheckout(ProjectOption project) =>
        IsPaletteProject(project) && Path.IsPathFullyQualified(project.Location) &&
        !IsNetworkEditorCitationPath(project.Location) && Directory.Exists(project.Location);

    private bool IsPaletteProjectResultThread(ThreadRecord thread, ProjectOption project) =>
        thread.ProjectId == project.Id && thread.LocalSideChatParentId is null && !thread.IsSettled && !IsSnoozed(thread);

    private static DateTimeOffset PaletteProjectResultTimestamp(ThreadRecord thread)
    {
        DateTimeOffset? latest = null;
        foreach (var turn in thread.Turns)
            if (!turn.IsInherited && turn.UserMessage.Length > 0 &&
                turn.Execution is { IsAgentWake: false, ScheduledPrompt: null, SenderThreadId: null,
                    DeliveryRunId: null, UserMessageAt: { } stamp } &&
                (latest is null || stamp > latest.Value))
                latest = stamp;
        // Legacy records may not have authored timestamps. Keep the
        // locally persisted activity fallback for those conversations.
        return latest ?? thread.LastActivityAt ?? DateTimeOffset.MinValue;
    }

    private async Task<bool> OpenPaletteDestinationAsync(string id, ThreadRecord? expected = null,
        ProjectOption? project = null, Func<ThreadRecord, bool>? eligible = null)
    {
        // A project picker owns a concrete checkout as well as a concrete thread.
        // Revalidate both before and after any pending editor save.
        ThreadRecord? Resolve() => FindPaletteThread(id) is { } current &&
            (project is null || current.ProjectId == project.Id && IsPaletteProject(project)) &&
            (expected is null || ReferenceEquals(expected, current)) &&
            eligible?.Invoke(current) != false ? current : null;

        if (Resolve() is null) return false;
        return await SelectWorkspaceDestinationAfterDraftAsync(() => ActiveThread?.ThreadId == id, () =>
        {
            if (Resolve() is not { } current) return false;
            SelectThread(current);
            return ActiveThread?.ThreadId == id;
        }) && ActiveThread?.ThreadId == id && Resolve() is not null;
    }

    internal async Task OpenPaletteMessageAsync(ThreadRecord thread, ThreadMessageHit hit, string query)
    {
        // Body queries never become persistent ranking history. Revalidate the
        // exact transcript and scope after any pending editor save.
        if (await OpenPaletteDestinationAsync(thread.ThreadId, thread))
            OpenThreadFindAt(query, hit, new ThreadSearchQuery(query).LiteralQuery);
    }

    internal async Task OpenPaletteThreadFromQueryAsync(PalettePickOrigin origin, ThreadSearchQuery? source)
    {
        // Navigation is still by explicit destination. A stale ranking receipt,
        // however, cannot become a metadata-only write after a pending save.
        if (!await OpenPaletteDestinationAsync(origin.ThreadId) || source is null ||
            FindPaletteThread(origin.ThreadId) is not { } current || current.ProjectId != origin.ProjectId ||
            current.ProjectName != origin.ProjectName || current.Title != origin.Title ||
            PaletteBranchTerm(current) != origin.Branch) return;

        try { PersistentEngine?.RecordPaletteThreadPick(origin, source, DateTimeOffset.UtcNow); }
        catch (System.Data.Common.DbException) { /* Opening the thread does not depend on the optional ranking memory. */ }
    }
}
