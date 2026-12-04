namespace LiberCode.Core.Projects;

/// <summary>A local sidebar preference; archived or unavailable projects do not restrict the visible scope.</summary>
public static class SidebarProjectScope
{
    public const string SettingKey = "workspace.sidebar.projectFilter";
    private const string MultiPrefix = "project-scope-v2:";

    public static string[] ReadSelection(string? stored) =>
        stored?.StartsWith(MultiPrefix, StringComparison.Ordinal) == true
            ? Normalize(ProjectPickerOrder.Read(stored[MultiPrefix.Length..]))
            : Read(stored) is { } legacy ? [legacy] : [];

    public static string WriteSelection(IEnumerable<string> preferred)
    {
        var ids = Normalize(preferred);
        return ids.Length switch
        {
            0 => "",
            1 when !ids[0].StartsWith(MultiPrefix, StringComparison.Ordinal) => ids[0],
            _ => MultiPrefix + ProjectPickerOrder.Write(ids),
        };
    }

    public static string[] ResolveSelection(IEnumerable<string> preferred, Func<string, bool> isAvailable) =>
        Normalize(preferred.Where(isAvailable));

    public static string[] ApplyChecklist(IEnumerable<string> preferred, IReadOnlySet<string> shown,
        IReadOnlySet<string> selected, Func<string, bool> isAvailable)
    {
        if (selected.Count == 0) return []; // no checkmarks is an explicit "all projects" choice
        var retained = preferred.Where(id => !shown.Contains(id) || !isAvailable(id));
        return Normalize(retained.Concat(selected.Where(id => shown.Contains(id) && isAvailable(id))));
    }

    private static string[] Normalize(IEnumerable<string> ids) =>
        ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToArray();

    public static string? Read(string? stored) => string.IsNullOrWhiteSpace(stored) ? null : stored;

    public static string? Resolve(string? preferredProjectId, Func<string, bool> isAvailable) =>
        preferredProjectId is { } id && isAvailable(id) ? id : null;
}
