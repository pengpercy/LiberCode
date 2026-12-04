namespace LiberCode.Core.Projects;

/// <summary>A local sidebar preference; archived or unavailable projects do not restrict the visible scope.</summary>
public static class SidebarProjectScope
{
    public const string SettingKey = "workspace.sidebar.projectFilter";

    public static string? Read(string? stored) => string.IsNullOrWhiteSpace(stored) ? null : stored;

    public static string? Resolve(string? preferredProjectId, Func<string, bool> isAvailable) =>
        preferredProjectId is { } id && isAvailable(id) ? id : null;
}
