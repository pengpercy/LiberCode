using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed record ProviderComposerAction(string Name, string Description, bool IsSkill = false, string? FilePath = null,
    string? Scope = null, string? DisplayName = null, string? ShortDescription = null, string? NativeSourceIdentity = null)
{
    public bool ClaudeExplicitInvocationOnly { get; init; }
}

public sealed record ProviderComposerCapabilities(IReadOnlyList<ProviderComposerAction> Actions, bool? SupportsImages = null)
{
    public static ProviderComposerCapabilities Empty { get; } = new([]);
}

public sealed partial class ProviderSetup
{
    public async Task<ProviderComposerCapabilities> ReadComposerCapabilitiesAsync(ProviderInstanceInfo instance,
        string directory, string secret, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(7));
        var ct = timeout.Token;
        var actions = new List<ProviderComposerAction>();
        bool? images = null;
        try
        {
            var launch = await PrepareTurnLaunchAsync(instance, secret, ct);
            if (launch is null) return ProviderComposerCapabilities.Empty;
            directory = launch.Remote?.Directory ?? directory;
            if (launch.Remote is null)
                await Task.Run(() => ReadLocalComposerActions(instance.Driver, launch, directory, actions, ct), ct);

            switch (instance.Driver)
            {
                case ProviderDriverKind.Codex:
                    var result = await ReadCodexSkillsAsync(instance, launch, directory, ct);
                    if (Field(result, "data") is { ValueKind: JsonValueKind.Array } roots)
                        foreach (var root in roots.EnumerateArray())
                            ReadActionArray(Field(root, "skills"), actions, skill: true, pathKey: "path");
                    break;
                case ProviderDriverKind.Claude:
                    using (var rpc = new RpcProcess(launch, ["-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
                        "--strict-mcp-config", "--mcp-config", "{\"mcpServers\":{}}"], ct, directory))
                    {
                        await rpc.SendAsync("{\"type\":\"control_request\",\"request_id\":\"composer\",\"request\":{\"subtype\":\"initialize\"}}", ct);
                        while (await rpc.ReadLineAsync(ct) is { } line)
                        {
                            var response = Field(Json(line), "response");
                            if (Text(response, "request_id") != "composer") continue;
                            ReadActionArray(Field(Field(response, "response"), "commands"), actions);
                            break;
                        }
                    }
                    break;
                case ProviderDriverKind.Pi:
                    if (NormalizePiArguments(launch.Arguments, out _) is not { } piArgs) break;
                    if (launch.Remote is null)
                        AddAction(actions, "compact", "Summarize the conversation and reduce context usage");
                    var piResponse = await ReadPiWorkspaceCommandsAsync(PiProbeLaunch(launch), piArgs, directory, ct);
                    ReadPiComposerCommands(piResponse, actions);
                    break;
                case ProviderDriverKind.OpenCode:
                    var inventory = await RunAsync(launch, ["debug", "skill", "--pure"], ct, directory);
                    ReadActionArray(Json(inventory.Output), actions, skill: true, pathKey: "location");
                    var config = await RunAsync(launch, ["debug", "config", "--pure"], ct, directory);
                    if (Field(Json(config.Output), "command") is { ValueKind: JsonValueKind.Object } configured)
                        foreach (var entry in configured.EnumerateObject())
                            AddAction(actions, entry.Name, Text(entry.Value, "description"));
                    break;
                case ProviderDriverKind.Antigravity:
                case ProviderDriverKind.AcpRegistry:
                    if (!OperatingSystem.IsWindows())
                        launch = launch with { Environment = new Dictionary<string, string>(launch.Environment) { ["BROWSER"] = "/usr/bin/false" } };
                    using (var rpc = new RpcProcess(launch, [], ct, directory))
                    {
                        var initialized = await InitializeAcpAsync(rpc, ct);
                        if (initialized.ValueKind != JsonValueKind.Object) break;
                        images = AcpClientDriver.ReadImageCapability(initialized);
                        // Agents advertise commands through a session update, before or just after session/new replies.
                        var received = false;
                        void ObserveCommands(JsonElement message)
                        {
                            var update = Field(Field(message, "params"), "update");
                            if (Text(update, "sessionUpdate") != "available_commands_update") return;
                            received = true;
                            ReadActionArray(Field(update, "availableCommands"), actions);
                        }
                        var response = await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"session/new\",\"params\":{\"cwd\":" + Quote(directory) + ",\"mcpServers\":[]}", false, ct, ObserveCommands);
                        if (Field(response, "result").ValueKind != JsonValueKind.Object || received) break;
                        using var notifications = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        notifications.CancelAfter(TimeSpan.FromMilliseconds(700));
                        while (!received && await rpc.ReadLineAsync(notifications.Token) is { } line)
                            ObserveCommands(Json(line));
                    }
                    break;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException or JsonException or InvalidDataException) { }

        cancellationToken.ThrowIfCancellationRequested();
        return new(actions.DistinctBy(action => (action.IsSkill, action.Name)).ToArray(), images);
    }

    private static void ReadPiComposerCommands(JsonElement response, List<ProviderComposerAction> actions)
    {
        if (Field(response, "commands") is not { ValueKind: JsonValueKind.Array } values) return;
        foreach (var entry in values.EnumerateArray())
        {
            var name = PiMetadata(entry, "name");
            if (name is null) continue;
            var description = PiMetadata(entry, "description") ?? "";
            if (PiMetadata(entry, "source") != "skill")
            {
                // Only the local native RPC provides the built-in. An extension
                // with this name cannot become an alternate dispatch path.
                if (name.TrimStart('/') != "compact") AddAction(actions, name, description);
                continue;
            }
            if (name.StartsWith("skill:", StringComparison.Ordinal)) name = name[6..];
            if (name.Length is 0 or > 160 || name.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch))) continue;
            var source = Field(entry, "sourceInfo");
            var contract = Field(entry, "interface");
            var path = PiMetadata(source, "path") ?? PiMetadata(entry, "path");
            var scope = PiMetadata(source, "scope") ?? PiMetadata(entry, "location");
            scope = scope?.ToLowerInvariant() switch
            {
                "global" or "personal" => "user",
                "workspace" or "local" => "project",
                _ => scope
            };
            actions.Add(new(name, description, true, path, scope,
                PiMetadata(entry, "displayName") ?? PiMetadata(source, "displayName") ?? PiMetadata(contract, "displayName"),
                PiMetadata(entry, "shortDescription") ?? PiMetadata(source, "shortDescription") ?? PiMetadata(contract, "shortDescription"),
                path ?? $"pi:skill:{name}"));
        }
    }

    private static string? PiMetadata(JsonElement record, string key) =>
        Text(record, key).Trim() is { Length: > 0 } selected ? selected : null;

    private static void ReadActionArray(JsonElement entries, List<ProviderComposerAction> actions, bool skill = false, string pathKey = "path")
    {
        if (entries.ValueKind != JsonValueKind.Array) return;
        foreach (var entry in entries.EnumerateArray())
        {
            if (Field(entry, "enabled").ValueKind == JsonValueKind.False) continue;
            AddAction(actions, entry.ValueKind == JsonValueKind.String ? entry.GetString()! : Text(entry, "name"),
                Text(entry, "shortDescription", "description"), skill, Text(entry, pathKey));
        }
    }

    private static void AddAction(List<ProviderComposerAction> actions, string name, string description,
        bool skill = false, string? path = null, bool claudeExplicitInvocationOnly = false)
    {
        name = name.TrimStart('/');
        if (name.StartsWith("skill:", StringComparison.Ordinal))
        {
            name = name[6..];
            skill = true;
        }
        if (name.Length is 0 or > 160 || name.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch))) return;
        actions.Add(new(name, description, skill, string.IsNullOrEmpty(path) ? null : path)
        {
            ClaudeExplicitInvocationOnly = claudeExplicitInvocationOnly
        });
    }

    private static void ReadLocalComposerActions(ProviderDriverKind kind, ProviderLaunch launch, string directory,
        List<ProviderComposerAction> actions, CancellationToken ct)
    {
        // These agents also discover skills on disk. Read bounded frontmatter only; never run skill files while suggesting them.
        var roots = kind switch
        {
            ProviderDriverKind.Claude => new[] { Path.Combine(directory, ".claude"), LocalClaudeSkillsHome(launch, directory) },
            ProviderDriverKind.Antigravity => new[] { Path.Combine(directory, ".agents"), Path.Combine(directory, ".gemini"),
                Path.Combine(UserHome, ".gemini"), Path.Combine(UserHome, ".gemini", "antigravity-cli"),
                launch.Environment.GetValueOrDefault("GEMINI_HOME", Path.Combine(UserHome, ".gemini")) },
            ProviderDriverKind.Cursor => new[] { Path.Combine(directory, ".cursor"), Path.Combine(directory, ".agents"), Path.Combine(UserHome, ".cursor") },
            _ => []
        };
        foreach (var root in roots.Distinct())
        {
            var skills = Path.Combine(root, "skills");
            if (!Directory.Exists(skills)) continue;
            foreach (var folder in Directory.EnumerateDirectories(skills).Take(250))
            {
                ct.ThrowIfCancellationRequested();
                var file = Path.Combine(folder, "SKILL.md");
                if (!File.Exists(file)) continue;
                try
                {
                    using var reader = File.OpenText(file);
                    var header = new char[ComposerSkillHeaderLimit];
                    var length = reader.ReadBlock(header, 0, header.Length);
                    var prefix = new string(header, 0, length);
                    var fields = ReadComposerSkillHeader(prefix,
                        requireClosed: kind == ProviderDriverKind.Antigravity, atEnd: length < header.Length);
                    if (fields is null) continue;
                    string Read(string key) => fields.FirstOrDefault(line => line.StartsWith(key, StringComparison.Ordinal))?[key.Length..].Trim().Trim('"', '\'') ?? "";
                    if (Read("user-invocable:") == "false") continue;
                    var explicitClaudeSkill = kind == ProviderDriverKind.Claude &&
                        ReadComposerSkillHeader(prefix, requireClosed: true, atEnd: length < header.Length) is { } complete &&
                        complete.Where(line => line.StartsWith("disable-model-invocation:", StringComparison.Ordinal)).ToArray() is [var flag] &&
                        flag["disable-model-invocation:".Length..].Trim() == "true";
                    AddAction(actions, Read("name:") is { Length: > 0 } name ? name : Path.GetFileName(folder), Read("description:"),
                        true, file, claudeExplicitInvocationOnly: explicitClaudeSkill);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal const int ComposerSkillHeaderLimit = 8192;

    internal static string[]? ReadComposerSkillHeader(string prefix, bool requireClosed, bool atEnd)
    {
        var lines = prefix.Split('\n');
        if (lines[0].Trim() != "---") return null;
        var closing = Array.FindIndex(lines, 1, line => line.Trim() == "---");
        if (requireClosed && (closing < 0 || closing == lines.Length - 1 && !atEnd))
            return null;
        return closing < 0 ? lines[1..] : lines[1..closing];
    }

    public static async Task<IReadOnlyList<string>> ListRemoteComposerFilesAsync(string host, string directory)
    {
        if (!IsValidSshHost(host) || string.IsNullOrWhiteSpace(directory)) return [];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try
        {
            var launch = new ProviderLaunch("git", [], new Dictionary<string, string>(), new(host, directory));
            var list = await RunAsync(launch, ["ls-files", "-z", "--cached", "--others", "--exclude-standard"], timeout.Token);
            return list.ExitCode == 0
                ? list.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToArray() : [];
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { return []; }
    }
}
