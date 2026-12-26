using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LiberCode.Contracts;

namespace LiberCode.Core.Projects;

public sealed record ProjectAction(string Id, string Name, string Command, string Icon = "play",
    string? Shortcut = null, bool RunOnWorktreeCreate = false, bool RunOnSettle = false,
    bool StopOnSettle = false, bool Async = true, string? PreviewUrl = null, bool AutoOpenPreview = false)
{
    public bool HasSameImportIdentity(ProjectAction other) =>
        string.Equals(Name?.Trim(), other.Name?.Trim(), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Command?.Trim(), other.Command?.Trim(), StringComparison.Ordinal);

    // A repository file describes available commands, not approval to run one
    // automatically. The user can opt in from the existing local action editor.
    public ProjectAction AsManualImport(string id) => this with
    {
        Id = id,
        Shortcut = null,
        RunOnWorktreeCreate = false,
        RunOnSettle = false,
        StopOnSettle = false,
        AutoOpenPreview = false
    };
}

public sealed record TrackedProjectFolder(string Path, string Name);

public sealed record ProjectConfiguration
{
    public string? Title { get; init; }
    public string? RemoteHost { get; init; }
    public bool Pinned { get; init; }
    public bool Archived { get; init; }
    public ModelSelection? DefaultModel { get; init; }
    public string[] DisabledProviderInstances { get; init; } = [];

    public bool IsProviderDisabled(string instanceId) => string.IsNullOrEmpty(RemoteHost) &&
        (DisabledProviderInstances ?? []).Contains(instanceId, StringComparer.Ordinal);
    public string? Workspace { get; init; }
    public int WorktreeIdleDays { get; init; }
    public int WorktreeSettledDays { get; init; }
    public bool CleanupDeletedWorktrees { get; init; }
    public bool CleanupIntegratedWorktrees { get; init; }
    public bool CleanupUnchangedWorktrees { get; init; }
    public string? CheckoutGrouping { get; init; }
    public string[] WorktreeExcludedRepositories { get; init; } = [];
    public bool OverridesActions { get; init; }
    public ProjectAction[] Actions { get; init; } = [];
    public TrackedProjectFolder[] Folders { get; init; } = [];
    public Dictionary<string, string> ActionApprovals { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> LayoutApprovals { get; init; } = new(StringComparer.Ordinal);

    // Local settings are replaced as a whole. Carry newer top-level options
    // through record copies without interpreting them as actions or permissions.
    [JsonInclude, JsonExtensionData]
    internal Dictionary<string, JsonElement>? UnknownOptions { get; set; }

    public const string GlobalActionsKey = "project.actions";
    public const string DeviceThreadWorkspaceKey = "threads.default-workspace";

    public static string SshThreadWorkspaceKey(string host) => $"{DeviceThreadWorkspaceKey}:ssh:{host}";

    public static string LocalCheckoutWorkspaceKey(string root)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return $"{DeviceThreadWorkspaceKey}:checkout:{CommandFingerprint(OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path)}";
    }

    public static string SshCheckoutWorkspaceKey(string host, string root) =>
        $"{DeviceThreadWorkspaceKey}:ssh-checkout:{CommandFingerprint(host + "\0" + root)}";

    public static string? ValidWorkspaceMode(string? mode) => mode is "local" or "worktree" ? mode : null;

    public static string ResolveThreadWorkspace(string? projectOverride, string? projectFile, string? deviceDefault,
        string? environmentDefault = null, string? checkoutOverride = null) =>
        ValidWorkspaceMode(checkoutOverride) ?? ValidWorkspaceMode(projectOverride) ?? ValidWorkspaceMode(projectFile) ?? ValidWorkspaceMode(environmentDefault)
        ?? ValidWorkspaceMode(deviceDefault) ?? "local";

    // Local user choices outrank recommendations from a checked-in file.
    public static string ResolveLocalThreadWorkspace(string? projectOverride, string? projectFile,
        string? deviceDefault, string? checkoutOverride = null) =>
        ValidWorkspaceMode(checkoutOverride) ?? ValidWorkspaceMode(projectOverride) ?? ValidWorkspaceMode(deviceDefault)
        ?? ValidWorkspaceMode(projectFile) ?? "local";

    public static string SettingKey(string projectId) => $"project.settings:{projectId}";

    public static ProjectConfiguration Read(string? json)
    {
        if (string.IsNullOrEmpty(json)) return new();
        try { return JsonSerializer.Deserialize(json, ProjectConfigurationJson.Default.ProjectConfiguration) ?? new(); }
        catch (JsonException) { return new(); }
    }

    public string Serialize() => JsonSerializer.Serialize(this, ProjectConfigurationJson.Default.ProjectConfiguration);

    public bool IsLayoutApproved(string kind, string command) =>
        LayoutApprovals.GetValueOrDefault(kind) == CommandFingerprint(command);

    public ProjectConfiguration ApproveLayout(string kind, string command, bool approved)
    {
        var approvals = new Dictionary<string, string>(LayoutApprovals, StringComparer.Ordinal);
        if (approved) approvals[kind] = CommandFingerprint(command);
        else approvals.Remove(kind);
        return this with { LayoutApprovals = approvals };
    }

    private static string CommandFingerprint(string command) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(command)));
}

public sealed record ProjectFile(string? IconPath, string? DefaultThreadEnvMode, string? WorktreeSubmodules,
    string[]? IgnoreRepositories, ProjectWorktreeLayout? WorktreeLayout, ProjectAction[]? Scripts, string? WorktreeSparsePatternsPath = null);

public sealed record ProjectWorktreeLayout(string Create, string? Remove);

public sealed record ProjectFileResult(ProjectFile? File = null, string? Error = null)
{
    private const int MaximumFileSize = 128 * 1024;

    public static ProjectFileResult Read(string directory)
    {
        if (!Path.IsPathFullyQualified(directory)) return new();
        // Linux uses the bounded descriptor-relative config reader even for
        // synchronous callers, rather than blocking on a FIFO or opening a
        // pathname which may have changed after a separate metadata check.
        if (OperatingSystem.IsLinux()) return ReadLocalLinuxAsync(directory, CancellationToken.None).GetAwaiter().GetResult();
        var path = Path.Combine(directory, "t3.json");
        if (!System.IO.File.Exists(path)) return new();
        try
        {
            using var file = System.IO.File.OpenRead(path);
            if (file.Length > MaximumFileSize) return new(Error: "t3.json exceeds 128 KB.");
            using var reader = new StreamReader(file);
            return Parse(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new(Error: ex.Message);
        }
    }

    public static async Task<ProjectFileResult> ReadAsync(ProjectMachine machine, string directory, CancellationToken token)
    {
        if (!machine.IsRemote)
            return OperatingSystem.IsLinux() && Path.IsPathFullyQualified(directory)
                ? await ReadLocalLinuxAsync(directory, token).ConfigureAwait(false)
                : Read(directory);
        try
        {
            var content = await machine.ReadTextAsync(machine.Resolve("t3.json", directory), MaximumFileSize, token);
            return content is null ? new() : Parse(content);
        }
        catch (IOException error)
        {
            return new(Error: error.Message);
        }
    }

    private static async Task<ProjectFileResult> ReadLocalLinuxAsync(string directory, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var (status, bytes) = await ProjectContentSearch.ReadProjectConfigAsync(directory, timeout.Token)
                .ConfigureAwait(false);
            if (status != ProjectContentSearch.ProjectConfigStatus.Read || bytes is null)
                return status switch
                {
                    ProjectContentSearch.ProjectConfigStatus.Absent or ProjectContentSearch.ProjectConfigStatus.Special => new(),
                    ProjectContentSearch.ProjectConfigStatus.TooLarge => new(Error: "t3.json exceeds 128 KB."),
                    ProjectContentSearch.ProjectConfigStatus.Refused => new(Error: "Cannot safely resolve t3.json in the project."),
                    _ => new(Error: "Cannot safely read t3.json.")
                };
            // Preserve the original StreamReader encoding/BOM behavior,
            // including ordinary UTF-16/32 config files and the 128 KiB cap.
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new StreamReader(stream);
            return Parse(reader.ReadToEnd());
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(Error: "Cannot safely read t3.json.");
        }
    }

    internal static ProjectFileResult Parse(string content)
    {
        try
        {
            var project = JsonSerializer.Deserialize(content, ProjectConfigurationJson.Default.ProjectFile);
            if (project is null ||
                project.DefaultThreadEnvMode is not (null or "local" or "worktree") ||
                project.WorktreeSubmodules is not (null or "recursive" or "top-level" or "none") ||
                project.WorktreeLayout is { } layout &&
                    (string.IsNullOrWhiteSpace(layout.Create) || layout.Create.Length > 4096 ||
                     layout.Remove is { } remove && (string.IsNullOrWhiteSpace(remove) || remove.Length > 4096)) ||
                project.Scripts is { Length: > 50 } ||
                project.Scripts?.Any(script => script is null || string.IsNullOrWhiteSpace(script.Name) ||
                    string.IsNullOrWhiteSpace(script.Command)) == true)
                return new(Error: "t3.json contains an invalid project setting.");
            // All repo-supplied paths are evaluated relative to this checkout,
            // including on a different OS from the desktop handling the file.
            var icon = RepositoryRelativePath(project.IconPath);
            if (project.IconPath is not null && icon is null)
                return InvalidPath("iconPath");
            var sparse = RepositoryRelativePath(project.WorktreeSparsePatternsPath);
            if (project.WorktreeSparsePatternsPath is not null && sparse is null)
                return InvalidPath("worktreeSparsePatternsPath");

            string[]? ignored = null;
            if (project.IgnoreRepositories is { } entries)
            {
                ignored = new string[entries.Length];
                for (var index = 0; index < entries.Length; index++)
                {
                    if (RepositoryRelativePath(entries[index]) is not { } relative)
                        return InvalidPath($"ignoreRepositories[{index}]");
                    ignored[index] = relative;
                }
            }

            return new(project with
            {
                IconPath = icon,
                WorktreeSparsePatternsPath = sparse,
                IgnoreRepositories = ignored,
                Scripts = project.Scripts is null ? null : ImportCandidates(project.Scripts)
            });
        }
        catch (JsonException error)
        {
            return new(Error: error.Message);
        }
    }

    private static ProjectAction[] ImportCandidates(ProjectAction[] scripts)
    {
        var candidates = new List<ProjectAction>(scripts.Length);
        foreach (var script in scripts)
        {
            // A duplicate label or command is ambiguous in the import UI.
            // The first equivalent row wins, without affecting saved actions.
            if (candidates.Any(candidate => candidate.HasSameImportIdentity(script))) continue;

            // t3.json has no trusted script identifier. Derive a display-only
            // ID independent of the supplied id; explicit import assigns a new
            // local ID instead. Compare trimmed identities, but keep the actual
            // command untouched for review and deliberate manual use.
            var name = script.Name.Trim();
            var key = name.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" +
                name + script.Command.Trim();
            var id = "project-file:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            candidates.Add(script with { Id = id });
        }
        return candidates.ToArray();
    }

    private static ProjectFileResult InvalidPath(string field) =>
        new(Error: $"t3.json: {field} must be a path relative to the project.");

    private static string? RepositoryRelativePath(string? value)
    {
        if (value is null || value.Length > 512 || value.Any(char.IsControl)) return null;
        // Recognize both separators, so a Windows drive/UNC spelling is
        // rejected on Linux too and portable paths have the same interpretation.
        var path = value.Trim().Replace('\\', '/');
        if (path.Length == 0 || path[0] == '/' || path.Contains(':')) return null;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part != ".").ToArray();
        if (parts.Length == 0 || parts[0] == "~" || parts.Any(part =>
            part is ".." || part.EndsWith('.') || part.EndsWith(' '))) return null;
        return string.Join('/', parts);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(ProjectConfiguration))]
[JsonSerializable(typeof(ProjectFile))]
internal sealed partial class ProjectConfigurationJson : JsonSerializerContext;
