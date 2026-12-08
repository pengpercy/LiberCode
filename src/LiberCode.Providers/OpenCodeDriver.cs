using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Providers;

/// <summary>Local OpenCode uses an owned v1 HTTP server. Explicit external and ACP routes remain separate.</summary>
public sealed class OpenCodeDriver : IStreamingProviderDriver, IDisposable
{
    private const string ManagedIdPrefix = "ocm_";
    private readonly AcpClientDriver _acp = new(ProviderDriverKind.OpenCode, "OpenCode", "opencode");
    private readonly OpenCodeLocalServerPool _servers;
    private readonly string _questionAttachmentRoot;
    private readonly ConcurrentDictionary<string, byte> _resuming = new(StringComparer.Ordinal);

    public OpenCodeDriver() : this(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30)) { }
    internal OpenCodeDriver(TimeSpan startup, TimeSpan idle, string? questionAttachmentRoot = null)
    {
        _servers = new(startup, idle);
        _questionAttachmentRoot = questionAttachmentRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".libercode", "opencode-question-attachments");
    }

    public ProviderDriverKind Kind => ProviderDriverKind.OpenCode;
    public string DisplayName => "OpenCode";
    public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) => _acp.ProbeAsync(cancellationToken);
    public void Dispose() => _servers.Dispose();

    public static bool UsesOwnedServer(ProviderLaunch? launch, ProviderConfiguration? config, RuntimeMode runtime,
        InteractionMode interaction, bool isDelegated) =>
        launch is { Remote: null, Arguments.Count: 0 } &&
        string.IsNullOrEmpty(config?.RemoteHost) && string.IsNullOrEmpty(config?.ServerUrl) &&
        string.IsNullOrEmpty(config?.LaunchArguments) && config?.AcpV2Preview != true &&
        interaction == InteractionMode.Default && runtime is RuntimeMode.Auto or RuntimeMode.FullAccess && !isDelegated;

    public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!UsesOwnedServer(request.Launch, request.Configuration, request.RuntimeMode, request.InteractionMode, request.IsDelegated))
        {
            // Managed IDs are not native IDs of configured HTTP or ACP transports.
            if (request.ResumeSessionId?.StartsWith(ManagedIdPrefix, StringComparison.Ordinal) == true)
                throw new InvalidOperationException("OpenCode 原会话的连接方式已变化，未发送消息。");
            await foreach (var item in _acp.ExecuteTurnAsync(request, cancellationToken)) yield return item;
            yield break;
        }
        var start = CreateStart(request);
        var origin = OriginIdentity(start, request.Selection.InstanceId);
        var prefix = ManagedIdPrefix + origin[..32] + "_";
        string? resume = null;
        if (request.ResumeSessionId is { } anchor)
        {
            if (!anchor.StartsWith(prefix, StringComparison.Ordinal) || anchor.Length > 160 ||
                !ProviderSessionCheckpoint.IsNativeSessionId(anchor[prefix.Length..]))
                throw new InvalidOperationException("OpenCode 原会话的工作目录、账号或连接方式已变化，未发送消息。");
            resume = anchor[prefix.Length..];
        }
        using var resumeScope = request.ResumeSessionId is { } existing ? OwnResume(existing) : null;
        using var operation = _servers.BeginOperation(cancellationToken);
        OpenCodeLocalServerPool.Lease? candidate;
        try { candidate = await _servers.AcquireAsync(start, origin, operation.Token); }
        catch (OpenCodeAuthenticatedNewerApiException) when (resume is null) { candidate = null; }
        if (candidate is null)
        {
            // Only a positive, authenticated v2 identification can take this
            // compatibility route. No session, prompt or other payload was sent.
            yield return new(ProviderStreamEventKind.PermissionNotice, "此 OpenCode 版本使用 ACP 启动新会话。");
            await foreach (var item in _acp.ExecuteOpenCodeFormsTurnAsync(request, _questionAttachmentRoot, operation.Token))
                yield return item;
            yield break;
        }
        using var lease = candidate;
        using var stop = operation.Token.Register(lease.Server.Stop);
        var owned = request with
        {
            WorkingDirectory = start.WorkingDirectory,
            Configuration = (request.Configuration ?? new()) with { ServerUrl = lease.Server.Url.AbsoluteUri },
            Launch = request.Launch! with
            {
                Environment = new Dictionary<string, string> { ["OPENCODE_SERVER_PASSWORD"] = lease.Server.Password }
            },
            ResumeSessionId = resume
        };
        if (!lease.Reused) yield return new(ProviderStreamEventKind.StartupPhase, "starting");
        var completed = false;
        await foreach (var item in OpenCodeServerTurn.ExecuteAsync(owned, operation.Token, lease.Server.Client,
            maximumNativeSessionLength: 160 - prefix.Length, requireSessionDirectory: true,
            ownedQuestionAttachmentRoot: _questionAttachmentRoot))
        {
            if (item.Kind == ProviderStreamEventKind.StartupPhase) continue;
            if (item.Kind == ProviderStreamEventKind.SessionIdentity)
            {
                var id = prefix + item.Text;
                if (ProviderSessionCheckpoint.IsNativeSessionId(id)) yield return item with { Text = id };
            }
            else
            {
                if (item.Kind == ProviderStreamEventKind.Completed) completed = true;
                yield return item;
            }
        }
        lease.Reusable = completed && !operation.IsCancellationRequested;
    }

    private ResumeScope OwnResume(string anchor)
    {
        if (!_resuming.TryAdd(anchor, 0))
            throw new InvalidOperationException("OpenCode 原会话正在运行，未重复发送消息。");
        return new(_resuming, anchor);
    }

    private sealed class ResumeScope(ConcurrentDictionary<string, byte> resumes, string anchor) : IDisposable
    {
        public void Dispose() => resumes.TryRemove(anchor, out _);
    }

    private static ProcessStartInfo CreateStart(ProviderTurnRequest request)
    {
        var launch = request.Launch!;
        if (!Path.IsPathFullyQualified(launch.Executable) || !File.Exists(launch.Executable))
            throw new InvalidOperationException("未找到 OpenCode 本机可执行文件。");
        var start = new ProcessStartInfo(launch.Executable)
        {
            WorkingDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.WorkingDirectory)),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        launch.Apply(start);
        return start;
    }

    private static string OriginIdentity(ProcessStartInfo start, string instance)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string? value)
        {
            var bytes = Encoding.UTF8.GetBytes(value ?? "");
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
        }
        void Stamp(string filename)
        {
            var file = new FileInfo(filename);
            Add(PhysicalPath(file.FullName));
            Add(file.Exists ? FormattableString.Invariant($"{file.Length}:{file.LastWriteTimeUtc.Ticks}:{file.CreationTimeUtc.Ticks}") : "missing");
        }
        Add("open-code-local-v1");
        Add(instance);
        Add(start.WorkingDirectory);
        Add(PhysicalPath(start.WorkingDirectory));
        Stamp(start.FileName);
        // Selectively bind environment that can change provider, connection,
        // native storage or account. Store only the hash in the session anchor.
        foreach (var pair in start.Environment.Where(pair =>
            pair.Key is "HOME" or "USERPROFILE" or "XDG_DATA_HOME" or "XDG_CONFIG_HOME" or "HTTP_PROXY" or "HTTPS_PROXY"
                or "ALL_PROXY" or "NO_PROXY" or "http_proxy" or "https_proxy" or "all_proxy" or "no_proxy" ||
            pair.Key.StartsWith("OPENCODE_", StringComparison.Ordinal) || pair.Key.EndsWith("_API_KEY", StringComparison.Ordinal) ||
            pair.Key.EndsWith("_AUTH_TOKEN", StringComparison.Ordinal) || pair.Key.EndsWith("_BASE_URL", StringComparison.Ordinal))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (pair.Key is "OPENCODE_SERVER_PASSWORD" or "OPENCODE_SERVER_USERNAME") continue;
            Add(pair.Key);
            Add(pair.Value);
        }
        var home = Env(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME") ??
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var data = Env("XDG_DATA_HOME");
        var config = Env("XDG_CONFIG_HOME");
        if (!string.IsNullOrEmpty(home) && Path.IsPathFullyQualified(home))
        {
            if (string.IsNullOrEmpty(data)) data = Path.Combine(home, ".local", "share");
            if (string.IsNullOrEmpty(config)) config = Path.Combine(home, ".config");
        }
        if (!string.IsNullOrEmpty(data)) Stamp(Path.Combine(FullPath(data), "opencode", "auth.json"));
        if (!string.IsNullOrEmpty(config))
        {
            Stamp(Path.Combine(FullPath(config), "opencode", "opencode.json"));
            Stamp(Path.Combine(FullPath(config), "opencode", "opencode.jsonc"));
        }
        if (Env("OPENCODE_CONFIG") is { Length: > 0 } explicitConfig)
            Stamp(FullPath(explicitConfig));
        if (Env("OPENCODE_CONFIG_DIR") is { Length: > 0 } explicitConfigDir)
        {
            Stamp(Path.Combine(FullPath(explicitConfigDir), "opencode.json"));
            Stamp(Path.Combine(FullPath(explicitConfigDir), "opencode.jsonc"));
        }
        for (DirectoryInfo? directory = new(start.WorkingDirectory); directory is not null; directory = directory.Parent)
        {
            Stamp(Path.Combine(directory.FullName, "opencode.json"));
            Stamp(Path.Combine(directory.FullName, "opencode.jsonc"));
        }
        return Convert.ToHexString(hash.GetHashAndReset());

        string? Env(string name) => start.Environment.TryGetValue(name, out var value) ? value : null;
        string FullPath(string path) => Path.GetFullPath(path, start.WorkingDirectory);
    }

    private static string PhysicalPath(string path)
    {
        var root = Path.GetPathRoot(path) ?? "";
        var parts = path[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < parts.Length; index++)
        {
            root = Path.Combine(root, parts[index]);
            FileSystemInfo item = index == parts.Length - 1 && File.Exists(root) ? new FileInfo(root) : new DirectoryInfo(root);
            if (item.LinkTarget is not null)
                root = item.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? throw new IOException("无法确认 OpenCode 的本机路径。");
        }
        return root;
    }
}
