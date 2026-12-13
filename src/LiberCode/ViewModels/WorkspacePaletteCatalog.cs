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

    private async Task<bool> OpenPaletteDestinationAsync(string id, ThreadRecord? expected = null, ProjectOption? project = null)
    {
        // A project picker owns a concrete checkout as well as a concrete thread.
        // Revalidate both before and after any pending editor save.
        ThreadRecord? Resolve() => FindPaletteThread(id) is { } current &&
            (project is null || current.ProjectId == project.Id && IsPaletteProject(project)) &&
            (expected is null || ReferenceEquals(expected, current)) ? current : null;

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

    internal async Task OpenPaletteThreadFromQueryAsync(string id, string query)
    {
        if (!await OpenPaletteDestinationAsync(id) || query.Length == 0) return;

        try { PersistentEngine?.RecordPaletteThreadPick(id, query, DateTimeOffset.UtcNow); }
        catch (System.Data.Common.DbException) { /* Opening the thread does not depend on the optional ranking memory. */ }
    }
}
