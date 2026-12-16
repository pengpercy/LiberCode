namespace LiberCode.Core.Preview;

/// <summary>Ancestor labels for an already scoped project-relative logical file path.</summary>
public static class WorkspaceFileTreeReveal
{
    public static IReadOnlyList<string> AncestorDirectories(string? relative)
    {
        if (relative is null || relative.Length is 0 or > 4096 ||
            relative.Contains('\\') || relative.Contains(':') || relative.Any(char.IsControl))
            return [];

        var parts = relative.Split('/');
        if (parts.Length > 64 || parts.Any(part => part.Length == 0 || part is "." or ".." or ".git"))
            return [];

        var ancestors = new string[parts.Length - 1];
        var offset = 0;
        for (var index = 0; index < ancestors.Length; index++)
        {
            offset += parts[index].Length;
            ancestors[index] = relative[..offset];
            offset++; // '/'
        }
        return ancestors;
    }
}
