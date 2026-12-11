namespace LiberCode.Core.Processes;

/// <summary>Prevent the Linux AppImage mount from shadowing user executables and libraries.</summary>
public static class AppImageChildEnvironment
{
    private static readonly string[] Markers = ["APPIMAGE", "APPDIR", "ARGV0", "OWD"];
    private static readonly string[] PathLists = ["PATH", "LD_LIBRARY_PATH", "XDG_DATA_DIRS", "GSETTINGS_SCHEMA_DIR"];

    public static string? GetInheritedSearchPath()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (!OperatingSystem.IsLinux()) return path;
        return FilterPath(path, Environment.GetEnvironmentVariable("APPDIR"), "PATH");
    }

    public static void StripInherited(IDictionary<string, string?> environment, bool linux)
    {
        if (!linux || !(environment.ContainsKey("APPIMAGE") || environment.ContainsKey("APPDIR"))) return;
        environment.TryGetValue("APPDIR", out var appDirectory);
        foreach (var marker in Markers)
            environment.Remove(marker);

        foreach (var key in PathLists)
        {
            if (!environment.TryGetValue(key, out var inherited)) continue;
            if (FilterPath(inherited, appDirectory, key) is { } kept)
                environment[key] = kept;
            else
                environment.Remove(key);
        }
    }

    private static string? FilterPath(string? path, string? appDirectory, string name)
    {
        if (path is null || string.IsNullOrEmpty(appDirectory)) return path;
        var root = Normalize(appDirectory);
        if (root.Length == 0) return path;

        var parts = name == "LD_LIBRARY_PATH" ? path.Split(':', ';') : path.Split(':');
        // Only use the current mount as evidence for the runtime's generated name.
        // Do not infer it from an arbitrary APPDIR, e.g. an unpackaged developer tree.
        var scrubOldMounts = name == "PATH" && appDirectory.StartsWith('/') && root.Length == 2 &&
            root[0] == "tmp" && IsLiberCodeRuntimeMountName(root[1]);
        var kept = parts.Where(segment => !IsWithinMount(segment, appDirectory.StartsWith('/'), root) &&
            !(scrubOldMounts && IsOldLiberCodeRuntimePath(segment))).ToArray();
        if (kept.Length == parts.Length) return path;
        // An empty entry means the current directory; retain it even if it is the only survivor.
        return kept.Length switch { 0 => null, 1 when kept[0].Length == 0 => ":", _ => string.Join(':', kept) };
    }

    private static bool IsOldLiberCodeRuntimePath(string segment)
    {
        if (!segment.StartsWith('/')) return false;
        var parts = Normalize(segment);
        return parts.Length >= 2 && parts[0] == "tmp" && IsLiberCodeRuntimeMountName(parts[1]) &&
            !parts.Contains("..", StringComparer.Ordinal);
    }

    private static bool IsLiberCodeRuntimeMountName(string name)
    {
        const string prefix = ".mount_LiberC"; // First six characters of the packaged AppImage filename.
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || name.Length != prefix.Length + 6) return false;
        foreach (var character in name.AsSpan(prefix.Length))
            if (!char.IsAsciiLetterOrDigit(character)) return false;
        return true;
    }

    private static string[] Normalize(string path) =>
        path.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(part => part != ".").ToArray();

    private static bool IsWithinMount(string segment, bool rootIsAbsolute, string[] root)
    {
        if (segment.StartsWith('/') != rootIsAbsolute) return false;
        var parts = Normalize(segment);
        // A .. segment may cross a symlink boundary. Preserve uncertain paths rather than
        // accidentally filtering user-owned locations that are not actually on the mount.
        return parts.Length >= root.Length && !parts.Contains("..", StringComparer.Ordinal) &&
            parts.AsSpan(0, root.Length).SequenceEqual(root);
    }
}
