using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed record ScopedProjectAction(ProjectOption? Project, ProjectAction Action, ProjectActionRoute? Route = null)
{
    public string Name => Action.Name;
    public string Command => Action.Command;
    public string Icon => Action.Icon;
    public string? Shortcut => Action.Shortcut;
}
