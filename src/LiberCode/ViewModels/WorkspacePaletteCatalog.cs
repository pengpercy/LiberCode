using LiberCode.Contracts;
using LiberCode.Core.Persistence;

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

    internal async Task OpenPaletteThreadFromQueryAsync(string id, string query)
    {
        if (FindPaletteThread(id) is null) return;
        if (!await SelectWorkspaceDestinationAfterDraftAsync(() => ActiveThread?.ThreadId == id, () =>
            {
                if (FindPaletteThread(id) is not { } current) return false;
                SelectThread(current);
                return ActiveThread?.ThreadId == id;
            }) || ActiveThread?.ThreadId != id || FindPaletteThread(id) is null || query.Length == 0) return;

        try { PersistentEngine?.RecordPaletteThreadPick(id, query, DateTimeOffset.UtcNow); }
        catch (System.Data.Common.DbException) { /* Opening the thread does not depend on the optional ranking memory. */ }
    }
}
