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
