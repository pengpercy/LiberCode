using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Processes;

namespace LiberCode.Providers;

public enum ProviderHealth
{
    Missing, SignedOut, Ready, Unverified, Misconfigured, ReadyWithUnknownLogin, RemoteUnavailable, ModelCatalogUnavailable, RuntimeIncompatible, AcpProtocolIncompatible, InstalledWithUncheckedLogin, AntigravityRuntimeIncompatible
}

public static class ProviderCatalogAvailability
{
    // Remember labels after an inconclusive probe or failed catalog read, not a sign-out or
    // removal. Cached metadata does not confer authentication or readiness.
    public static ProviderDetection RetainModelMetadata(ProviderInstanceInfo previous, ProviderDetection detected) =>
        (detected.Health is ProviderHealth.Unverified or ProviderHealth.ModelCatalogUnavailable) && detected.Instance.IsAvailable &&
        !detected.Instance.IsAuthenticated && detected.Instance.Models.Count == 0 &&
        previous.InstanceId == detected.Instance.InstanceId && previous.Driver == detected.Instance.Driver &&
        previous.Configuration == detected.Instance.Configuration && previous.Models.Count > 0
            ? detected with { Instance = detected.Instance with { Models = previous.Models } }
            : detected;
}

public sealed record ProviderDetection(ProviderInstanceInfo Instance, ProviderHealth Health, string Executable = "",
    IReadOnlyList<ProviderAuthMethod>? AuthMethods = null)
{
    public string? Detail { get; init; }
    public IReadOnlyList<string>? DetailValues { get; init; }
    public string? Version { get; init; }
}

public sealed record ProviderAuthMethod(string Id, string Label, string Type, IReadOnlyList<string> Arguments,
    IReadOnlyList<string> EnvironmentVariables);

public sealed record ProviderLaunch(string Executable, IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment, RemoteProviderExecution? Remote = null)
{
    public IReadOnlyList<string> RemovedEnvironment { get; init; } = [];
    internal IReadOnlyList<ModelDescriptor> MuseModelCatalog { get; init; } = [];

    public void Apply(ProcessStartInfo start)
    {
        AppImageChildEnvironment.StripInherited(start.Environment, OperatingSystem.IsLinux());
        foreach (var key in RemovedEnvironment)
            start.Environment.Remove(key);
        foreach (var argument in Arguments)
            start.ArgumentList.Add(argument);
        foreach (var (key, value) in Environment)
            start.Environment[key] = value;
    }
}

public sealed partial class ProviderSetup(string dataDirectory)
{
    private static readonly string UserHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string[] SearchDirectories =
    [
        Path.Combine(UserHome, ".local/bin"), Path.Combine(UserHome, ".local/share/mise/shims"),
        Path.Combine(UserHome, ".opencode/bin"), Path.Combine(UserHome, ".cargo/bin"),
        Path.Combine(UserHome, ".bun/bin"), Path.Combine(UserHome, ".npm-global/bin"),
        Path.Combine(UserHome, "go/bin"), "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/bin"
    ];

    public static string DefaultExecutable(ProviderDriverKind kind) => kind switch
    {
        ProviderDriverKind.Antigravity => "agy",
        ProviderDriverKind.Cursor => "cursor-agent",
        ProviderDriverKind.Kiro => "kiro-cli",
        ProviderDriverKind.AcpRegistry => "",
        ProviderDriverKind.OpenCode => "opencode",
        _ => kind.ToString().ToLowerInvariant()
    };

    public static string? FindExecutable(ProviderDriverKind kind, string configured = "")
    {
        var name = configured.Trim();
        if (name.Length > 0)
            return FindCommand(name);
        var result = FindCommand(DefaultExecutable(kind));
        if (result is not null || kind != ProviderDriverKind.Cursor) return result;
        // “agent” is also installed by other providers. Use Cursor's own install directory for that alias.
        return FindCommand(Path.Combine(UserHome, ".cursor/bin/agent"));
    }

    private static string SearchPath => BuildSearchPath(AppImageChildEnvironment.GetInheritedSearchPath(), SearchDirectories);

    // Ignore the same cwd-relative entries for both discovery and the PATH
    // passed to children. Path text itself is literal: do not trim/expand it.
    internal static string BuildSearchPath(string? inherited, IEnumerable<string> fallback,
        Func<string, bool>? directoryExists = null)
    {
        directoryExists ??= Directory.Exists;
        var supplied = (inherited ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(IsSearchDirectory);
        var availableFallback = fallback.Where(path => IsSearchDirectory(path) && directoryExists(path));
        return string.Join(Path.PathSeparator, supplied.Concat(availableFallback)
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal));
    }

    private static bool IsSearchDirectory(string path) => !path.Any(char.IsControl) && Path.IsPathFullyQualified(path);
    private static string? FindCommand(string command) => FindCommand(command, SearchPath);

    internal static string? FindCommand(string command, string searchPath)
    {
        if (command.Length == 0)
            return null;
        command = ExpandHome(command);
        var names = OperatingSystem.IsWindows() && !Path.HasExtension(command) ? new[] { command + ".exe", command } : [command];
        if (Path.IsPathRooted(command) || command.Contains('/') || command.Contains('\\'))
            return names.Where(File.Exists).Select(Path.GetFullPath).FirstOrDefault(IsExecutable);
        return searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(IsSearchDirectory)
            .SelectMany(directory => names.Select(name => Path.Combine(directory, name)))
            .FirstOrDefault(IsExecutable);
    }

    private static bool IsExecutable(string path)
    {
        if (!File.Exists(path)) return false;
        if (OperatingSystem.IsWindows()) return true;
        try
        {
            return (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        // File.Exists may accept a symlink whose target disappeared. Keep searching PATH.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string ExpandHome(string path) => path.StartsWith("~/", StringComparison.Ordinal)
        || path.StartsWith("~\\", StringComparison.Ordinal) ? Path.Combine(UserHome, path[2..]) : path;

    public static string[] ParseArguments(string text) => CliArguments.Tokenize(text);

    // Match Claude's settings field exactly: blank or 100000–1000000 in ASCII,
    // without suffixes, leading zeroes or culture-specific number formatting.
    private static bool ValidAutoCompactWindow(ProviderDriverKind kind, string? value) =>
        string.IsNullOrEmpty(value) || kind == ProviderDriverKind.Claude &&
        (value == "1000000" || value.Length == 6 && value[0] != '0' && value.All(char.IsAsciiDigit));

    public static string? Validate(ProviderDriverKind kind, ProviderConfiguration config, string secret)
    {
        if (!ValidAutoCompactWindow(kind, config.AutoCompactWindow))
            return "Claude 自动压缩阈值须为 100000 到 1000000 的整数，或留空。";
        try
        {
            var args = ParseArguments(config.LaunchArguments);
            if (kind == ProviderDriverKind.Pi)
            {
                if (NormalizePiArguments(args, out var agentDirectory) is null)
                    return PiInvalidArgumentsDetail;
                if (config.RemoteHost.Length == 0 && agentDirectory is not null)
                {
                    var localPath = ExpandHome(agentDirectory);
                    if (Path.IsPathFullyQualified(localPath) && File.Exists(localPath))
                        return PiAgentDirectoryIsFile;
                }
            }
        }
        catch (FormatException) { return "启动参数中的引号未闭合。"; }
        if (config.RemoteHost.Length > 0)
        {
            if (!IsValidSshHost(config.RemoteHost)) return "请输入有效的 SSH 主机或别名。";
            if (secret.Length > 0 || config.ServerUrl.Length > 0 || config.RegistryVersion.Length > 0
                || kind == ProviderDriverKind.Cursor && config.LoginMethod == "sdk"
                || kind == ProviderDriverKind.Codex && config.LoginMethod == "managed"
                || kind == ProviderDriverKind.Antigravity && config.LoginMethod is "gemini-api-key" or "agent-platform")
                return "此 SSH 设备使用远程 CLI 和设备上的凭据。";
        }
        if (ValidateLocalPaths(kind, config) is { } pathsError)
            return pathsError;
        if (config.RemoteHost.Length == 0 && ValidateProxySettings(config.Proxy) is { } proxyError)
            return proxyError;
        if (kind == ProviderDriverKind.Claude && config.RemoteHost.Length == 0 && !string.IsNullOrWhiteSpace(config.HomePath))
        {
            try { _ = ResolveLocalClaudeHome(config.HomePath); }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
            {
                return "Claude 配置目录无效。";
            }
        }
        if (kind == ProviderDriverKind.OpenCode && config.ServerUrl.Length > 0 && !TryServerUri(config.ServerUrl, out _))
            return "服务器地址必须是有效的 HTTP 或 HTTPS URL。";
        if (kind == ProviderDriverKind.AcpRegistry && config.BinaryPath.Length == 0 && config.RegistryVersion.Length == 0)
            return "请输入本地 ACP 可执行文件。";
        if (kind != ProviderDriverKind.Antigravity)
            return null;
        var hasCloud = config.CloudProject.Length > 0 && config.CloudRegion.Length > 0;
        return config.LoginMethod switch
        {
            "gemini-api-key" when secret.Length == 0 => "请在 Antigravity 提供方设置中输入 Gemini API 密钥。",
            "oauth-business" when !hasCloud => "Gemini Enterprise 需要在 Antigravity 提供方设置中填写 GCP 项目和位置。",
            "agent-platform" when !hasCloud && secret.Length == 0 => "Agent Platform 需要在 Antigravity 提供方设置中填写 API 密钥，或 GCP 项目和位置。",
            _ => null
        };
    }

    private static bool TryServerUri(string text, out Uri? uri) => Uri.TryCreate(text, UriKind.Absolute, out uri)
        && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;

    public ProviderLaunch? CreateLaunch(ProviderInstanceInfo instance, string secret, bool forTurn = true)
    {
        var config = instance.Configuration ?? new();
        if (!ValidAutoCompactWindow(instance.Driver, config.AutoCompactWindow) ||
            ValidateLocalPaths(instance.Driver, config) is not null) return null;
        if (config.RemoteHost.Length > 0) return CreateRemoteLaunch(instance, forTurn);
        if (instance.Driver == ProviderDriverKind.Cursor && config.LoginMethod == "sdk")
            return CreateCursorSdkTurn(instance, secret);
        if (instance.Driver == ProviderDriverKind.AcpRegistry && config.RegistryVersion.Length > 0)
            return DecorateLocalLaunch(CreateRegistryLaunch(config), instance.Driver, config);
        var executable = FindExecutable(instance.Driver, config.BinaryPath);
        if (executable is null)
            return null;
        var environment = new Dictionary<string, string> { ["PATH"] = SearchPath };
        var args = new List<string>();
        if (instance.Driver == ProviderDriverKind.Codex)
        {
            if (config.LoginMethod == "managed")
            {
                environment["CODEX_HOME"] = CodexAccountPath(instance);
                environment["OPENAI_API_KEY"] = "";
            }
            else if (config.HomePath.Length > 0) environment["CODEX_HOME"] = ExpandHome(config.HomePath);
        }
        // Prefer Claude's environment override, leaving user --settings and Thinking arguments intact.
        if (forTurn && config.AutoCompactWindow is { Length: > 0 } window)
            environment["CLAUDE_CODE_AUTO_COMPACT_WINDOW"] = window;
        if (instance.Driver == ProviderDriverKind.Claude && !string.IsNullOrWhiteSpace(config.HomePath))
            environment["CLAUDE_CONFIG_DIR"] = ResolveLocalClaudeHome(config.HomePath);
        if (instance.Driver == ProviderDriverKind.Antigravity)
        {
            var profile = Path.Combine(dataDirectory, "providers", instance.InstanceId, "antigravity");
            var acp = Path.Combine(profile, "antigravity-acp");
            Directory.CreateDirectory(acp);
            // agy reads these settings for both the interactive login and ACP sessions.
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                if (config.CloudProject.Length > 0) writer.WriteString("project", config.CloudProject);
                if (config.CloudRegion.Length > 0) writer.WriteString("location", config.CloudRegion);
                writer.WriteStartObject("auth");
                writer.WriteString("type", config.LoginMethod.Length == 0 ? "oauth-personal" : config.LoginMethod);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            var stagedSettings = Path.Combine(acp, $"settings.{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllBytes(stagedSettings, buffer.ToArray());
                File.Move(stagedSettings, Path.Combine(acp, "settings.json"), overwrite: true);
            }
            finally { File.Delete(stagedSettings); }
            args.AddRange(["acp", "--gemini-dir", profile, "--app-data-dir", "antigravity-acp"]);
            environment["GEMINI_HOME"] = profile;
            environment["AGY_ACP_FORCE_FILE_STORAGE"] = "1";
            environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
            if (config.LoginMethod is "" or "oauth-personal")
                environment["SSH_CONNECTION"] = Environment.GetEnvironmentVariable("SSH_CONNECTION") ?? "127.0.0.1 0 127.0.0.1 0";
            if (config.LoginMethod == "gemini-api-key") environment["GEMINI_API_KEY"] = secret;
            if (config.LoginMethod == "agent-platform") environment["GOOGLE_API_KEY"] = secret;
        }
        if (instance.Driver == ProviderDriverKind.Cursor && secret.Length > 0)
            environment["CURSOR_API_KEY"] = secret;
        if (instance.Driver == ProviderDriverKind.Grok && secret.Length > 0)
            environment["XAI_API_KEY"] = secret;
        if (instance.Driver == ProviderDriverKind.Kiro && secret.Length > 0)
            environment["KIRO_API_KEY"] = secret;
        if (instance.Driver == ProviderDriverKind.Claude && secret.Length > 0)
            environment["ANTHROPIC_API_KEY"] = secret;
        if (instance.Driver == ProviderDriverKind.Claude && config.ServerUrl.Length > 0)
            environment["ANTHROPIC_BASE_URL"] = config.ServerUrl;
        if (instance.Driver == ProviderDriverKind.OpenCode && secret.Length > 0)
            environment["OPENCODE_SERVER_PASSWORD"] = secret;
        if (forTurn || instance.Driver == ProviderDriverKind.AcpRegistry)
            args.AddRange(ParseArguments(config.LaunchArguments));
        var launch = new ProviderLaunch(executable, args, environment);
        if (instance.Driver == ProviderDriverKind.Muse)
            launch = PrepareMuseLaunch(launch with { MuseModelCatalog = instance.Models.ToArray() });
        return DecorateLocalLaunch(launch, instance.Driver, config);
    }

    public ProviderLaunch? CreateLogin(ProviderInstanceInfo instance, bool deviceCode = false)
    {
        string? piAgentDirectory = null;
        if (instance.Driver == ProviderDriverKind.Pi && instance.Configuration is { } piConfig)
        {
            if (Validate(instance.Driver, piConfig, "") is not null) return null;
            _ = NormalizePiArguments(ParseArguments(piConfig.LaunchArguments), out piAgentDirectory);
        }
        var launch = CreateLaunch(instance, "", forTurn: false);
        if (launch is null)
            return null;
        string[]? args = instance.Driver switch
        {
            ProviderDriverKind.Codex => deviceCode ? ["login", "--device-auth"] : ["login"],
            ProviderDriverKind.Claude => instance.Configuration?.LoginMethod == "console" ? ["auth", "login", "--console"] : ["auth", "login"],
            ProviderDriverKind.Antigravity when instance.Configuration?.LoginMethod is not ("gemini-api-key" or "agent-platform") => ["--login"],
            ProviderDriverKind.OpenCode when string.IsNullOrEmpty(instance.Configuration?.ServerUrl) => ["auth", "login"],
            ProviderDriverKind.Pi => PiAgentDirectoryArguments(piAgentDirectory),
            ProviderDriverKind.Cursor or ProviderDriverKind.Grok or ProviderDriverKind.Fx or ProviderDriverKind.Kiro or ProviderDriverKind.Muse => ["login"],
            _ => null
        };
        return args is null ? null : WrapRemoteLogin(launch with { Arguments = [.. launch.Arguments, .. args] });
    }

    public static string? SetupUrl(ProviderDriverKind driver) => driver switch
    {
        ProviderDriverKind.Codex => "https://developers.openai.com/codex/cli/",
        ProviderDriverKind.Claude => "https://code.claude.com/docs/en/setup",
        ProviderDriverKind.Antigravity => "https://antigravity.google/download",
        ProviderDriverKind.Cursor => "https://cursor.com/docs/cli/installation",
        ProviderDriverKind.OpenCode => "https://opencode.ai/docs/",
        ProviderDriverKind.Grok => "https://docs.x.ai/developers/quickstart",
        ProviderDriverKind.Kiro => "https://kiro.dev/docs/cli/installation/",
        ProviderDriverKind.Pi => "https://pi.dev/",
        ProviderDriverKind.AcpRegistry => "https://agentclientprotocol.com/registry",
        _ => null
    };

    public static IReadOnlyList<ModelDescriptor> ConfiguredModels(ProviderInstanceInfo instance) =>
        (instance.Configuration?.CustomModels ?? "").Split([',', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal).Select(id => Model(instance.Driver, id, id)).ToArray();

    private static ModelDescriptor Model(ProviderDriverKind driver, string id, string? label) =>
        new(id, string.IsNullOrWhiteSpace(label) ? id : label, driver, [], "");

    private sealed record CommandResult(int ExitCode, string Output, string Error);

    internal static ProcessStartInfo StartInfo(ProviderLaunch launch, IReadOnlyList<string> arguments, bool rpc = false, string? workingDirectory = null)
    {
        var start = new ProcessStartInfo(launch.Executable)
        {
            UseShellExecute = false, WorkingDirectory = workingDirectory ?? UserHome,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = rpc
        };
        if (rpc) start.StandardInputEncoding = new UTF8Encoding(false);
        launch.Apply(start);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return WrapRemote(start, launch);
    }

    private static async Task<CommandResult> RunAsync(ProviderLaunch launch, string[] args, CancellationToken ct, string? workingDirectory = null)
    {
        var result = await ProviderProbeProcess.RunAsync(StartInfo(launch, args, workingDirectory: workingDirectory), ct);
        return new(result.ExitCode, result.Output, result.Error);
    }

    internal sealed class RpcProcess : IDisposable
    {
        private readonly Process _process;
        private readonly Task _stderr;
        private readonly ProviderStartupFrameReader _stdout;
        private readonly bool _isLocalCodexAppServer;
        private int _id;

        public RpcProcess(ProviderLaunch launch, string[] args, CancellationToken ct, string? workingDirectory = null,
            bool discardError = false)
            : this(StartInfo(launch, args, rpc: true, workingDirectory), args is ["app-server"], launch.Remote is null, ct,
                discardError: discardError) { }

        public RpcProcess(ProcessStartInfo start, bool isCodexAppServer, bool local, CancellationToken ct,
            bool environmentPrepared = false, bool discardCodexError = false, bool discardError = false)
        {
            _isLocalCodexAppServer = isCodexAppServer && local;
            if (isCodexAppServer)
                (_process, _stderr) = CodexProcessSession.Start(start, _isLocalCodexAppServer, ct, environmentPrepared, discardCodexError);
            else
            {
                _process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch provider.");
                _stderr = discardError
                    ? _process.StandardError.BaseStream.CopyToAsync(Stream.Null)
                    : _process.StandardError.ReadToEndAsync(ct);
            }
            _stdout = new(_process.StandardOutput);
        }

        public bool HasExited => _process.HasExited;
        public int? ObservedExitCode => _process.HasExited ? _process.ExitCode : null;
        public Task WaitForExitAsync(CancellationToken ct) => _process.WaitForExitAsync(ct);
        public void Stop() => ProviderProcess.Stop(_process);
        public ValueTask<string?> ReadLineAsync(CancellationToken ct) => _stdout.ReadUnboundedLineAsync(ct);
        public ValueTask<string?> ReadBoundedLineAsync(CancellationToken ct) => _stdout.ReadStartupLineAsync(ct);

        public ProviderLineReader ReadTurnOutput(CancellationToken ct, Action<string, ProviderApprovals>? observe = null) =>
            new(_stdout.ReadUnboundedLineAsync, ct, observe);

        public async Task SendAsync(string message, CancellationToken ct)
        {
            await _process.StandardInput.WriteLineAsync(message.AsMemory(), ct);
            await _process.StandardInput.FlushAsync(ct);
        }

        public async Task<JsonElement> RequestAsync(string body, bool pi, CancellationToken ct, Action<JsonElement>? onNotification = null)
        {
            var id = ++_id;
            await SendAsync("{\"id\":" + (pi ? JsonSerializer.Serialize(id.ToString(), LiberCodeJsonContext.Default.String) : id.ToString()) + "," + body + "}", ct);
            while (await _stdout.ReadStartupLineAsync(ct) is { } line)
            {
                if (!line.AsSpan().TrimStart().StartsWith("{")) continue;
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.TryGetProperty("id", out var responseId) && responseId.ToString() == id.ToString())
                    return doc.RootElement.Clone();
                onNotification?.Invoke(doc.RootElement);
            }
            return default;
        }

        public Task CompleteSuccessfulLocalCodexProbeAsync(CancellationToken ct) =>
            _isLocalCodexAppServer ? CodexProbeCompletion.FinishAsync(_process, ct) : Task.CompletedTask;

        public void Dispose()
        {
            ProviderProcess.Stop(_process);
            _ = _stderr.Exception;
            _process.Dispose();
        }
    }

    private static JsonElement Field(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;

    private static string Text(JsonElement value, params string[] keys) =>
        keys.Select(key => Field(value, key)).FirstOrDefault(field => field.ValueKind == JsonValueKind.String).ToString();

    private static JsonElement Json(string text)
    {
        try { using var doc = JsonDocument.Parse(text); return doc.RootElement.Clone(); }
        catch (JsonException) { return default; }
    }

    private static IReadOnlyList<ModelDescriptor> Models(JsonElement array, ProviderDriverKind driver,
        Func<JsonElement, string> id, params string[] labelKeys) => array.ValueKind == JsonValueKind.Array
        ? array.EnumerateArray().Select(item => Model(driver, id(item), Text(item, labelKeys))).Where(item => item.Id.Length > 0).ToArray()
        : [];

    [GeneratedRegex(@"(?i)\b(not logged in|not signed in|not authenticated|unauthenticated|unauthorized|credentials.not.configured|signed out|login required)\b")]
    private static partial Regex SignedOut();
}
