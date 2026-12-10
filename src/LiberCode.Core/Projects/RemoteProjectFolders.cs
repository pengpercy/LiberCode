using System.Text.Json;

namespace LiberCode.Core.Projects;

public static partial class ProjectWorkspace
{
    public static async Task<string?> ResolveFolderAsync(ProjectMachine machine, string root, string input, CancellationToken token)
    {
        if (!machine.IsRemote)
        {
            var local = ResolveFolder(root, input);
            return local is not null && Directory.Exists(local) ? local : null;
        }
        var target = await ResolveRemoteInputAsync(machine, root, input, token);
        if (target is null) return null;
        var output = await machine.ShellAsync("""
            if [ -d "$1" ]; then cd "$1" && pwd -P; fi
            """, [target], token);
        return output.StartsWith('/') ? output.TrimEnd('\r', '\n') : null;
    }

    private static async Task<string?> ResolveRemoteInputAsync(ProjectMachine machine, string root, string input, CancellationToken token)
    {
        var path = input.Trim();
        if (path.Length == 0 || path.Contains('\0')) return null;
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal))
            return machine.Resolve(path.Length == 1 ? "." : path[2..], await machine.HomeAsync(token));
        return machine.Resolve(path, root);
    }

    public static async Task<IReadOnlyList<ProjectFolder>> ListFoldersAsync(ProjectMachine machine, string root,
        ProjectConfiguration settings, ProjectFile? file, CancellationToken token)
    {
        if (!machine.IsRemote) return ListFolders(root, settings, file);
        root = await ResolveFolderAsync(machine, root, root, token)
            ?? throw new IOException($"Project folder is unavailable: {root}");
        const string scan = """
            root=$1
            shift
            [ -d "$root" ] || { printf 'Project folder is unavailable: %s\n' "$root" >&2; exit 3; }
            emit() {
                if [ -e "$2/.git" ]; then state=git
                elif [ -d "$2" ]; then state=directory
                else state=missing
                fi
                printf '%s\000%s\000%s\000' "$1" "$2" "$state"
            }
            if [ -e "$root/.git" ]; then emit root "$root"; fi
            for folder do emit tracked "$folder"; done
            for folder in "$root"/*; do
                [ -d "$folder" ] && [ ! -L "$folder" ] || continue
                [ "${folder##*/}" != node_modules ] || continue
                if [ -d "$folder/.git" ]; then emit detected "$folder"
                elif [ ! -e "$folder/.git" ]; then
                    for child in "$folder"/*; do
                        [ -d "$child/.git" ] && [ ! -L "$child" ] && emit detected "$child"
                    done
                fi
            done
            for workspace in "$root"/*.code-workspace; do
                if [ -f "$workspace" ]; then printf 'config\000%s\000file\000' "$workspace"; break; fi
            done
            """;
        var tracked = settings.Folders.Take(MaximumTrackedFolders)
            .Where(folder => machine.IsAbsolute(folder.Path))
            .GroupBy(folder => machine.Resolve(folder.Path, root), machine.PathComparer)
            .ToDictionary(group => group.Key, group => group.First().Name, machine.PathComparer);
        var ignored = new HashSet<string>(machine.PathComparer);
        foreach (var path in file?.IgnoreRepositories ?? [])
            if (await ResolveRemoteInputAsync(machine, root, path, token) is { } excluded) ignored.Add(excluded);

        var output = await machine.ShellAsync(scan, [root, ..tracked.Keys], token);
        var fields = output.Split('\0');
        var result = new Dictionary<string, ProjectFolder>(machine.PathComparer);
        string? workspacePath = null;
        var trackedCount = 0;
        for (var i = 0; i + 3 < fields.Length; i += 3)
        {
            var (kind, path, state) = (fields[i], fields[i + 1], fields[i + 2]);
            if (kind == "config") { workspacePath = path; continue; }
            if (kind != "root" && (ignored.Contains(path) || machine.Contains(path, root))) continue;
            if (kind == "detected" && result.Count - Math.Max(0, trackedCount - DiscoveryBatchLimit) >= DiscoveryResultLimit)
                continue;
            if (result.TryAdd(path, new(path, tracked.GetValueOrDefault(path) ?? machine.Name(path), kind, state == "git", state != "missing"))
                && kind == "tracked")
                trackedCount++;
        }

        if (workspacePath is not null)
        {
            try
            {
                var json = await machine.ReadTextAsync(workspacePath, 131072, token);
                if (!string.IsNullOrEmpty(json))
                {
                    using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("folders", out var entries) && entries.ValueKind == JsonValueKind.Array)
                        foreach (var entry in entries.EnumerateArray().Take(DiscoveryBatchLimit))
                        {
                            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("path", out var value) ||
                                value.ValueKind != JsonValueKind.String ||
                                await ResolveRemoteInputAsync(machine, root, value.GetString()!, token) is not { } path ||
                                result.ContainsKey(path) || ignored.Contains(path) || machine.Contains(path, root)) continue;
                            var exists = await machine.DirectoryExistsAsync(path, token);
                            var git = exists && (await machine.EntryAsync(machine.Resolve(".git", path), token)).Exists;
                            var name = entry.TryGetProperty("name", out var label) && label.ValueKind == JsonValueKind.String
                                ? label.GetString() : null;
                            result.TryAdd(path, new(path, name ?? machine.Name(path), "workspace", git, exists));
                        }
                }
            }
            catch (JsonException) { }
        }
        return result.Values.ToArray();
    }
}
