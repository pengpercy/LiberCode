using System.Globalization;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Projects;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private const int ClaudeSettingsMaxBytes = 256 * 1024;

    // Read only the data needed for display. Unlike starting the provider in the
    // checkout, this cannot run workspace hooks, plugins, commands, or prompts.
    // The provider remains authoritative when executing the actual turn.
    public static async Task<ModelDescriptor> ReadClaudeWorkspaceEffortAsync(ProviderInstanceInfo provider,
        ModelDescriptor model, ProjectMachine machine, string projectDirectory, string workingDirectory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var baseline = Array.IndexOf(ClaudeEffortRanks, model.ClaudeMachineEffortCap);
        if (provider.Driver != ProviderDriverKind.Claude || model.EffortLevels.Count == 0 || baseline < 0 ||
            FindClaudeCatalogEntry(model.Id) is not { } known ||
            !string.Equals(machine.Host ?? "", provider.Configuration?.RemoteHost ?? "", StringComparison.Ordinal) ||
            !machine.IsAbsolute(projectDirectory) || !machine.IsAbsolute(workingDirectory) ||
            !UsesOrdinaryClaudeSettings(provider.Configuration?.LaunchArguments))
            return model;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(machine.IsRemote ? 8 : 3));
        var ct = timeout.Token;
        try
        {
            var checkout = machine.Resolve(workingDirectory, workingDirectory);
            var project = machine.Resolve(projectDirectory, projectDirectory);
            var shared = await ReadClaudeWorkspaceSettingsFileAsync(machine, checkout, "settings.json", ct);
            var local = await ReadClaudeWorkspaceSettingsFileAsync(machine, checkout, "settings.local.json", ct);
            if (await TryReadClaudeLocalSettingsRootAsync(machine, project, checkout, ct) is { } root &&
                !machine.SamePath(root, checkout))
            {
                // Claude treats the checkout-local and legacy starting-directory files
                // as one source. Root wins for duplicate top-level keys.
                var rootLocal = await ReadClaudeWorkspaceSettingsFileAsync(machine, root, "settings.local.json", ct);
                local = MergeClaudeLocalSettings(local, rootLocal);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var cap = LowestClaudeEffortCap(known.Id, [shared, local], baseline);
            return cap < baseline ? LabelClaudeEffortCap(model, cap) : model;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return model; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException or JsonException)
        {
            // A late transport failure after the user changed scope is
            // cancellation, not a successful projection of an absent setting.
            cancellationToken.ThrowIfCancellationRequested();
            // Never print settings or path details; normal launch handles diagnostics.
            return model;
        }
    }

    private static bool UsesOrdinaryClaudeSettings(string? arguments)
    {
        try
        {
            return string.IsNullOrWhiteSpace(arguments) || !ParseArguments(arguments).Any(argument =>
                argument.Split('=', 2)[0] is "--settings" or "--setting-sources" or "--bare" or "--worktree" or "-w");
        }
        catch (FormatException) { return false; }
    }

    private static async Task<JsonElement> ReadClaudeWorkspaceSettingsFileAsync(ProjectMachine machine, string root,
        string fileName, CancellationToken ct)
    {
        var folder = machine.Resolve(".claude", root);
        var path = machine.Resolve(fileName, folder);
        if (!machine.Contains(root, path)) return default;
        await machine.EnsureWorkspacePathAsync(root, path, ct);
        ct.ThrowIfCancellationRequested();
        string? contents;
        if (!machine.IsRemote && OperatingSystem.IsWindows())
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & (FileAttributes.Device | FileAttributes.ReparsePoint)) != 0)
                return default;
            await using var stream = File.OpenRead(path);
            if (stream.Length > ClaudeSettingsMaxBytes) return default;
            var data = new byte[ClaudeSettingsMaxBytes + 1];
            var count = await stream.ReadAtLeastAsync(data, data.Length, false, ct);
            ct.ThrowIfCancellationRequested();
            contents = count > ClaudeSettingsMaxBytes ? null : Encoding.UTF8.GetString(data, 0, count);
        }
        else
        {
            // Fixed POSIX code only; root-derived names travel as arguments, not as code.
            // Reject non-regular files and links before opening (a FIFO could hang).
            var result = await machine.RunAsync(root, "/bin/sh", ["-c", """
                [ ! -L "$1" ] && [ ! -L "$2" ] && [ ! -L "$3" ] && [ -f "$3" ] && [ -r "$3" ] || exit 0
                printf 'f\000'
                exec /usr/bin/head -c "$4" "$3"
                """, "libercode", root, folder, path, (ClaudeSettingsMaxBytes + 1).ToString(CultureInfo.InvariantCulture)], ct);
            ct.ThrowIfCancellationRequested();
            if (result.ExitCode != 0) throw new IOException("Claude project settings could not be read.");
            contents = result.StdOut.StartsWith("f\0", StringComparison.Ordinal) &&
                Encoding.UTF8.GetByteCount(result.StdOut.AsSpan(2)) <= ClaudeSettingsMaxBytes ? result.StdOut[2..] : null;
        }
        if (contents is null) return default;
        try
        {
            using var document = JsonDocument.Parse(contents.TrimStart('\uFEFF'), new JsonDocumentOptions { MaxDepth = 32 });
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : default;
        }
        catch (JsonException) { return default; }
    }

    private static JsonElement MergeClaudeLocalSettings(JsonElement checkout, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return checkout;
        if (checkout.ValueKind != JsonValueKind.Object) return root;
        // Extract only keys used by the cap resolver, not unrelated settings.
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            foreach (var key in new[] { "maxEffortLevel", "modelSettings" })
            {
                var value = Field(root, key);
                if (value.ValueKind == JsonValueKind.Undefined) value = Field(checkout, key);
                if (value.ValueKind == JsonValueKind.Undefined) continue;
                writer.WritePropertyName(key);
                value.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        using var merged = JsonDocument.Parse(output.ToArray());
        return merged.RootElement.Clone();
    }

    private static async Task<string?> TryReadClaudeLocalSettingsRootAsync(ProjectMachine machine, string registeredProject,
        string workingDirectory, CancellationToken ct)
    {
        if (!machine.IsRemote && OperatingSystem.IsWindows()) return null;
        var workingGit = await ClaudeGitPathsAsync(machine, workingDirectory, ct);
        if (workingGit is not { } work) return null;
        var mainRoot = machine.Parent(work.CommonDirectory);
        if (mainRoot is null || machine.Name(work.CommonDirectory) != ".git" ||
            !ContainsClaudeProject(machine, mainRoot, registeredProject)) return null;
        // A linked worktree's .git file can name an arbitrary path. Trust only
        // a main checkout already covering the registered project and independently
        // confirmed to be a checkout of exactly the same repository.
        var registeredGit = machine.SamePath(registeredProject, workingDirectory)
            ? work : await ClaudeGitPathsAsync(machine, registeredProject, ct);
        if (registeredGit is not { } registered ||
            !machine.SamePath(registered.TopLevel, mainRoot) ||
            !machine.SamePath(registered.CommonDirectory, work.CommonDirectory))
            return null;
        var home = await machine.HomeAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (machine.SamePath(home, mainRoot)) return null;
        return mainRoot;
    }

    private static bool ContainsClaudeProject(ProjectMachine machine, string root, string project)
    {
        if (machine.Contains(root, project)) return true;
        if (machine.IsRemote || !OperatingSystem.IsMacOS()) return false;

        // Git reports physical paths, while Finder and TMPDIR can use macOS aliases.
        for (var ancestor = project; ancestor is not null; ancestor = machine.Parent(ancestor))
            if (machine.SamePath(root, ancestor)) return true;
        return false;
    }

    private static async Task<(string TopLevel, string CommonDirectory)?> ClaudeGitPathsAsync(ProjectMachine machine,
        string directory, CancellationToken ct)
    {
        var result = await machine.RunAsync(directory, "git", ["--no-optional-locks", "rev-parse", "--path-format=absolute",
            "--show-toplevel", "--git-common-dir"], ct);
        ct.ThrowIfCancellationRequested();
        var paths = result.StdOut.TrimEnd('\n', '\r').Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        return result.ExitCode == 0 && paths.Length == 2 && paths.All(machine.IsAbsolute)
            ? (machine.Resolve(paths[0], directory), machine.Resolve(paths[1], directory)) : null;
    }
}
