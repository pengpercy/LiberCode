using LiberCode.Contracts;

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
}
