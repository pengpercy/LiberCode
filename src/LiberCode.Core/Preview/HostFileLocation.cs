namespace LiberCode.Core.Preview;

/// <summary>A display-only segment of a host file name. Does not grant access or authorize navigation.</summary>
public sealed record HostFileLocationPart(string Label, string Path, bool IsFile);

public static class HostFileLocation
{
    public static IReadOnlyList<HostFileLocationPart> Describe(string path)
    {
        if (path.Length is 0 or > 4096 || path.Any(char.IsControl)) return [];
        var unc = path.StartsWith(@"\\", StringComparison.Ordinal);
        var drive = path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';
        if (!unc && !drive && path[0] != '/') return [];
        var windows = unc || drive;
        char[] separators = windows ? new[] { '\\', '/' } : ['/'];
        if (separators.Contains(path[^1])) return [];
        var parts = path.Split(separators, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 64 || parts.Length < (unc ? 3 : drive ? 2 : 1) ||
            parts.Any(part => part is "." or ".." || part.Length > 255) ||
            unc && parts[0] == "?" || windows && parts.Skip(drive ? 1 : 0).Any(part => part.Contains(':'))) return [];
        var result = new HostFileLocationPart[parts.Length];
        var current = unc ? @"\\" : windows ? "" : "/";
        var separator = windows ? '\\' : '/';
        for (var i = 0; i < parts.Length; i++)
        {
            if (i == 0) current += parts[i];
            else if (drive && i == 1) current += parts[i];
            else current = string.Concat(current, separator, parts[i]);
            if (drive && i == 0) current += separator;
            result[i] = new(parts[i], current, i == parts.Length - 1);
        }
        return result;
    }
}
