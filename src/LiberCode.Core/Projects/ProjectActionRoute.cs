namespace LiberCode.Core.Projects;

/// <summary>An explicit action belongs to the project, conversation and checkout displayed when it was offered.</summary>
public sealed record ProjectActionRoute(string ProjectId, string? ThreadId, string Checkout, string? Host)
{
    public bool Matches(ProjectActionRoute current) =>
        string.Equals(ProjectId, current.ProjectId, StringComparison.Ordinal) &&
        string.Equals(ThreadId, current.ThreadId, StringComparison.Ordinal) &&
        string.Equals(Host, current.Host, StringComparison.Ordinal) &&
        (Host is null ? ProjectWorkspace.PathComparer : StringComparer.Ordinal).Equals(Checkout, current.Checkout);

    public static bool IsStillConfigured(ProjectAction offered, IReadOnlyList<ProjectAction> actions) =>
        actions.Count(action => string.Equals(action.Id, offered.Id, StringComparison.Ordinal)) == 1 &&
        actions.Contains(offered);
}
