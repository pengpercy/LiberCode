using System.Diagnostics;
using System.Text.Json;
using LiberCode.Core.Git;

namespace LiberCode.Core.Projects;

public sealed record ProjectFolder(string Path, string Name, string Source, bool IsRepository, bool Exists);

public static partial class ProjectWorkspace
{
    public const int MaximumTrackedFolders = 128;
    private const int DiscoveryBatchLimit = 50;
    private const int DiscoveryResultLimit = 2 * DiscoveryBatchLimit;
    public static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string? ResolveFolder(string root, string input)
    {
        if (!Path.IsPathFullyQualified(root) || string.IsNullOrWhiteSpace(input)) return null;
        try
        {
            var path = input.Trim();
            if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.Length == 1 ? "" : path[2..]);
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, root));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    // A checked-in editor workspace path is a literal filename, not a
    // text-entry field. Trimming before resolving can turn " notes" into
    // the different existing sibling "notes". Keep the independent manual
    // tracked-folder resolver and its legacy home shorthand untouched.
    private static string? ResolveLinuxWorkspaceFolder(string root, string input, out bool observeLiteral)
    {
        observeLiteral = false;
        if (string.IsNullOrWhiteSpace(input) || input.Contains('\0')) return null;
        try
        {
            var trimmed = input.Trim();
            var path = input == trimmed && (input == "~" || input.StartsWith("~/", StringComparison.Ordinal))
                ? ResolveFolder(root, input) // Preserve existing non-ambiguous shorthand.
                : Path.TrimEndingDirectorySeparator(Path.GetFullPath(input, root));
            if (path is null || path != path.Trim()) return null;
            // The new alias subset is intentionally narrower than general
            // workspace references. Only a retained leading ASCII space in
            // a relative name may get an ordinary same-root descriptor witness.
            if (input != trimmed)
            {
                if (!ContainsFolder(root, path) ||
                    !Path.GetRelativePath(root, path).StartsWith(' ')) return null;
                observeLiteral = true;
            }
            return path;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        { return null; }
    }

    public static IReadOnlyList<ProjectFolder> ListFolders(string root, ProjectConfiguration settings, ProjectFile? file)
    {
        var folders = new Dictionary<string, ProjectFolder>(PathComparer);
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root)) return [];
        var ignored = (file?.IgnoreRepositories ?? []).Select(path => ResolveFolder(root, path)).OfType<string>().ToHashSet(PathComparer);
        var submodules = ProjectGitmodules.ReadExcludedPaths(root);
        bool Include(string path, string source)
        {
            if (source != "root" && (ignored.Contains(path) || ContainsFolder(path, root))) return false;
            // Root-declared submodules follow their owning checkout. Only
            // automatically discovered/workspace-listed paths are excluded;
            // an explicit user's tracked folder remains their own choice.
            if ((source is "workspace" or "detected") && ContainsFolder(root, path) &&
                submodules.Contains(Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/')))
                return false;
            return true;
        }

        void Add(string path, string? name, string source, bool? observedRepository = null)
        {
            if (!Include(path, source)) return;
            // A corrected literal uses the handle-relative observation, not
            // another pathname dereference of the new name.
            var folder = new ProjectFolder(path, string.IsNullOrWhiteSpace(name) ? Path.GetFileName(path) : name,
                source, observedRepository ?? IsRepository(path), observedRepository.HasValue || Directory.Exists(path));
            if (source == "detected" && folders.GetValueOrDefault(path)?.Source == "workspace")
                folders[path] = folder;
            else
                folders.TryAdd(path, folder);
        }

        if (IsRepository(root)) Add(root, null, "root");
        foreach (var folder in settings.Folders.Take(MaximumTrackedFolders))
            if (ResolveFolder(root, folder.Path) is { } path) Add(path, folder.Name, "tracked");
        // Additional explicit folders must not increase or crowd out the old discovery budget.
        var extraTrackedFolders = Math.Max(0, folders.Values.Count(folder => folder.Source == "tracked") - DiscoveryBatchLimit);
        if (OperatingSystem.IsLinux())
        {
            var workspaceEntries = ProjectCodeWorkspace.ReadFolders(root, DiscoveryBatchLimit);
            using var literalBudget = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            foreach (var entry in workspaceEntries)
            {
                if (entry.Path is not { } value || ResolveLinuxWorkspaceFolder(root, value, out var literal) is not { } path)
                    continue;
                if (!literal) { Add(path, entry.Name, "workspace"); continue; }
                if (!Include(path, "workspace") || folders.ContainsKey(path)) continue;
                var repository = ProjectContentSearch.ObserveLeadingWorkspaceFolderAsync(root,
                    Path.GetRelativePath(root, path), literalBudget.Token).ConfigureAwait(false).GetAwaiter().GetResult();
                if (repository is bool observed) Add(path, entry.Name, "workspace", observed);
            }
        }
        else try
        {
            var workspace = new DirectoryInfo(root).EnumerateFiles("*.code-workspace").OrderBy(file => file.Name).FirstOrDefault();
            if (workspace is { Length: < 131072 })
            {
                using var stream = workspace.OpenRead();
                using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty("folders", out var entries) && entries.ValueKind == JsonValueKind.Array)
                    foreach (var entry in entries.EnumerateArray().Take(DiscoveryBatchLimit))
                        if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("path", out var folderValue) &&
                            folderValue.ValueKind == JsonValueKind.String && ResolveFolder(root, folderValue.GetString()!) is { } path)
                            Add(path, entry.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null, "workspace");
            }

        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        try
        {
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            IEnumerable<string> Children(string directory) => Directory.EnumerateDirectories(directory, "*", options)
                .Where(path => !Path.GetFileName(path).StartsWith('.') && Path.GetFileName(path) != "node_modules");
            foreach (var child in Children(root).Take(1000))
            {
                if (Directory.Exists(Path.Combine(child, ".git"))) Add(child, null, "detected");
                else if (!IsRepository(child))
                    foreach (var nested in Children(child).Where(path => Directory.Exists(Path.Combine(path, ".git"))).Take(DiscoveryBatchLimit))
                        Add(nested, null, "detected");
                if (folders.Count - extraTrackedFolders >= DiscoveryResultLimit) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return folders.Values.ToArray();
    }

    public static bool ContainsFolder(string directory, string path)
    {
        var relative = Path.GetRelativePath(directory, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public static bool IsRepository(string path) =>
        Directory.Exists(Path.Combine(path, ".git")) || File.Exists(Path.Combine(path, ".git"));

    public static async Task<WorktreeCreationResult> CreateCustomWorktreeAsync(string projectRoot, ProjectConfiguration settings,
        ProjectFile file, ProjectWorktreeLayout layout, string branch, string? baseRef, CancellationToken token, string? worktreesRoot = null)
    {
        var storage = worktreesRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".libercode", "worktrees");
        try
        {
            var workspace = await new ManagedProjectWorktrees(storage).CreateAsync(projectRoot, settings,
                file with { WorktreeLayout = layout }, branch, baseRef, token);
            return new(true, workspace.ProjectPath, branch);
        }
        catch (System.IO.IOException error) { return new(false, projectRoot, branch, error.Message); }
    }

    public static async Task<string[]> ListFilesAsync(string root, ProjectConfiguration? settings, CancellationToken token = default)
    {
        var git = new GitWorkspaceService();
        var paths = new HashSet<string>(PathComparer);
        var folders = settings is null ? [] : ListFolders(root, settings, ProjectFileResult.Read(root).File);
        foreach (var directory in folders.Where(folder => folder.Source != "workspace" && folder.Exists)
                     .Select(folder => folder.Path).Prepend(root).Distinct(PathComparer))
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<string>? gitFiles = null;
            try { gitFiles = await git.ListWorkspaceFilesAsync(directory, token); }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { }
            if (gitFiles is not null)
            {
                foreach (var path in gitFiles.Take(20000 - paths.Count))
                    paths.Add(Path.GetFullPath(path, directory));
            }
            else if (Directory.Exists(directory))
            {
                var ignored = new HashSet<string>([".git", "node_modules", "bin", "obj", ".venv", ".DS_Store"], StringComparer.OrdinalIgnoreCase);
                var pending = new Queue<string>();
                pending.Enqueue(directory);
                var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                while (paths.Count < 20000 && pending.TryDequeue(out var folder))
                    foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
                    {
                        token.ThrowIfCancellationRequested();
                        if (ignored.Contains(entry.Name)) continue;
                        if (entry is DirectoryInfo) pending.Enqueue(entry.FullName);
                        else paths.Add(entry.FullName);
                        if (paths.Count >= 20000) break;
                    }
            }
            if (paths.Count >= 20000) break;
        }
        return paths.OrderBy(path => path, PathComparer).ToArray();
    }

    public static async Task<string[]> ListManagedFilesAsync(ManagedProjectWorktree workspace, CancellationToken token = default)
    {
        var paths = new HashSet<string>(PathComparer);
        var roots = workspace.Checkouts.Select(checkout => checkout.Path)
            .Concat(workspace.Links.Where(link => Directory.Exists(link.Path)).Select(link => link.Path))
            .Prepend(workspace.ProjectPath).Distinct(PathComparer);
        foreach (var folder in roots.Where(Directory.Exists))
        {
            paths.UnionWith((await ListFilesAsync(folder, null, token)).Take(20000 - paths.Count));
            if (paths.Count >= 20000) break;
        }
        paths.UnionWith(workspace.Links.Where(link => File.Exists(link.Path)).Select(link => link.Path).Take(20000 - paths.Count));
        return paths.OrderBy(path => path, PathComparer).ToArray();
    }

    public static async Task<(int ExitCode, string Output)> RunScriptAsync(string root, string command,
        IReadOnlyDictionary<string, string>? environment = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var windows = OperatingSystem.IsWindows();
        var start = new ProcessStartInfo(windows ? "cmd.exe" : "/bin/sh")
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (windows) { start.ArgumentList.Add("/d"); start.ArgumentList.Add("/c"); }
        else start.ArgumentList.Add("-c");
        start.ArgumentList.Add(command);
        if (environment is not null)
            foreach (var (key, value) in environment) start.Environment[key] = value;
        using var process = Process.Start(start) ?? throw new IOException("Could not launch the project command.");
        using var stop = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        var output = ReadScriptOutputAsync(process.StandardOutput, token);
        var errors = ReadScriptOutputAsync(process.StandardError, token);
        await process.WaitForExitAsync(token);
        return (process.ExitCode, (await output + "\n" + await errors).Trim());
    }

    private static async Task<string> ReadScriptOutputAsync(StreamReader reader, CancellationToken token)
    {
        const int limit = 16384;
        var output = new System.Text.StringBuilder();
        var buffer = new char[4096];
        while (await reader.ReadAsync(buffer.AsMemory(), token) is var length && length > 0)
            output.Append(buffer, 0, Math.Min(length, limit - output.Length));
        return output.ToString();
    }
}
