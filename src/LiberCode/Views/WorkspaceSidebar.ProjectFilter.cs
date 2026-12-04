using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private void AddProjectFilterMenu(ContextMenu menu, MainWindowViewModel workspace, ThreadRecord thread)
    {
        Add(menu, workspace.IsOnlySidebarProject(thread.ProjectId) ? "显示所有项目" : "按此项目筛选",
            () => workspace.ToggleProjectFilter(thread));
        Add(menu, "筛选项目…", () => ChooseSidebarProjects(workspace),
            workspace.Projects.Count(project => !project.IsArchived) > 1);
    }

    private async void ChooseSidebarProjects(MainWindowViewModel workspace)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var projects = workspace.Settings.OrderedProjectOptions.Where(project => !project.IsArchived).ToArray();
        if (projects.Length < 2) return;
        var shown = projects.Select(project => project.Id).ToHashSet(StringComparer.Ordinal);
        var selected = await PreviewDialog.ChooseSidebarProjectsAsync(owner, projects, workspace.IsInPreferredSidebarFilter);
        if (selected is not null)
            workspace.ApplySidebarProjectChecklist(shown, selected);
    }
}
