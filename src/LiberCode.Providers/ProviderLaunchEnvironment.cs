using System.Diagnostics;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    internal static readonly IReadOnlyList<string> ClaudeHostSessionKeys = Array.AsReadOnly(new[]
    {
        "CLAUDECODE", "CLAUDE_CODE_SESSION_ID", "CLAUDE_CODE_HOST_SESSION_ID",
        "CLAUDE_CODE_CHILD_SESSION", "CLAUDE_CODE_SESSION_ATTENDED",
        "CLAUDE_CODE_MESSAGING_SOCKET", "CLAUDE_CODE_MESSAGING_TOKEN", "CLAUDE_CODE_EXECPATH",
        "CLAUDE_CODE_DESKTOP_APP_VERSION", "CLAUDE_EFFORT", "CLAUDE_PID", "CLAUDE_AGENT_SDK_VERSION",
        "ELECTRON_RUN_AS_NODE"
    });

    internal static void RemoveClaudeHostSessionEnvironment(ProcessStartInfo start)
    {
        foreach (var key in ClaudeHostSessionKeys)
            start.Environment.Remove(key);
    }

    private static string ResolveLocalClaudeHome(string configured)
    {
        var path = configured.Trim();
        return Path.GetFullPath(path == "~" ? UserHome : ExpandHome(path));
    }

    private static string LocalClaudeSkillsHome(ProviderLaunch launch, string workingDirectory)
    {
        var configured = launch.Environment.GetValueOrDefault("CLAUDE_CONFIG_DIR");
        if (string.IsNullOrWhiteSpace(configured) && launch.Remote is null)
            configured = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (string.IsNullOrWhiteSpace(configured) || launch.Remote is not null)
            return Path.Combine(UserHome, ".claude");
        try { return Path.GetFullPath(configured, Path.GetFullPath(workingDirectory)); }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            return Path.Combine(UserHome, ".claude");
        }
    }

    // Match what is actually passed to local/remote execution, without reading the
    // local desktop's gateway configuration on behalf of a remote instance.
    internal static bool HasClaudeEndpointOverride(ProviderLaunch launch) =>
        launch.Environment.TryGetValue("ANTHROPIC_BASE_URL", out var configured)
            ? !string.IsNullOrWhiteSpace(configured)
            : launch.Remote is null && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_BASE_URL"));

    public static bool SupportsLocalProcessProxy(ProviderDriverKind driver, ProviderConfiguration configuration) =>
        string.IsNullOrEmpty(configuration.RemoteHost) &&
        (driver != ProviderDriverKind.OpenCode || string.IsNullOrWhiteSpace(configuration.ServerUrl));

    internal static string? ValidateProxySettings(ProviderProxySettings? proxy)
    {
        if (proxy is null) return null;
        if (!IsValidProxyUrl(proxy.Http) || !IsValidProxyUrl(proxy.Https) || !IsValidProxyUrl(proxy.All))
            return "代理地址必须是有效的 HTTP、HTTPS 或 SOCKS 地址，且不含凭据、路径或查询参数。";
        var noProxy = proxy.NoProxy ?? "";
        if (noProxy.Length > 4096 || noProxy.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not
                ('.' or '-' or '_' or '*' or ':' or '/' or '[' or ']' or ',' or ' ' or '\t')))
            return "NO_PROXY 只接受用逗号分隔的主机名、IP 地址或网段。";
        return null;
    }

    private static bool IsValidProxyUrl(string? value) => string.IsNullOrEmpty(value) ||
        value.Length <= 2048 && !value.Any(char.IsWhiteSpace) && !value.Contains('@') &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Host.Length > 0 && uri.UserInfo.Length == 0 &&
        (uri.AbsolutePath is "" or "/") && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        uri.Scheme is "http" or "https" or "socks4" or "socks4a" or "socks5" or "socks5h";

    private static string? NormalizeProviderLocalPath(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (value.Length > 4096 || value.Any(char.IsControl) || value.Contains("://", StringComparison.Ordinal))
            throw new ArgumentException("Invalid provider path.");
        var expanded = value == "~" ? UserHome : ExpandHome(value);
        if (!Path.IsPathFullyQualified(expanded))
            throw new ArgumentException("A provider path must be absolute.");
        return Path.GetFullPath(expanded);
    }

    private static string? ValidateLocalPaths(ProviderDriverKind driver, ProviderConfiguration configuration)
    {
        if (configuration.LocalPaths is not { } paths) return null;
        if (!SupportsLocalProcessProxy(driver, configuration))
            return "本机环境路径仅适用于本机启动的提供方。";
        if (driver != ProviderDriverKind.Pi && !string.IsNullOrEmpty(paths.PiAgentDirectory))
            return "PI_CODING_AGENT_DIR 仅适用于 Pi。";
        try
        {
            var pi = NormalizeProviderLocalPath(paths.PiAgentDirectory);
            if (pi is not null && File.Exists(pi))
                return "PI_CODING_AGENT_DIR 必须指向目录，不能指向文件。";
            _ = NormalizeProviderLocalPath(paths.SslCertFile);
            _ = NormalizeProviderLocalPath(paths.NodeExtraCaCerts);
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            return "本机环境路径必须是绝对路径，或以 ~/ 开头。";
        }
        return null;
    }

    internal static ProviderLaunch? DecorateLocalLaunch(ProviderLaunch? launch, ProviderDriverKind driver,
        ProviderConfiguration configuration)
    {
        if (launch is null || launch.Remote is not null || !SupportsLocalProcessProxy(driver, configuration)) return launch;
        if (driver == ProviderDriverKind.Claude)
            launch = launch with { RemovedEnvironment = ClaudeHostSessionKeys };
        if (ValidateLocalPaths(driver, configuration) is not null) return null;
        var proxy = ValidateProxySettings(configuration.Proxy) is null ? configuration.Proxy : null;
        if (proxy is null && configuration.LocalPaths is null) return launch;
        var environment = new Dictionary<string, string>(launch.Environment, OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (configuration.LocalPaths is { } paths)
        {
            AddPath("PI_CODING_AGENT_DIR", paths.PiAgentDirectory);
            AddPath("SSL_CERT_FILE", paths.SslCertFile);
            AddPath("NODE_EXTRA_CA_CERTS", paths.NodeExtraCaCerts);
        }

        if (proxy is null) return launch with { Environment = environment };
        Add("HTTP_PROXY", proxy.Http);
        Add("HTTPS_PROXY", proxy.Https);
        Add("ALL_PROXY", proxy.All);
        Add("NO_PROXY", proxy.NoProxy);
        if (string.IsNullOrEmpty(proxy.NoProxy) &&
            (!string.IsNullOrEmpty(proxy.Http) || !string.IsNullOrEmpty(proxy.Https) || !string.IsNullOrEmpty(proxy.All)) &&
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NO_PROXY")) &&
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("no_proxy")) &&
            !environment.ContainsKey("NO_PROXY") && !environment.ContainsKey("no_proxy"))
        {
            Add("NO_PROXY", CodexProxyEnvironment.DefaultLoopbackNoProxy);
        }
        return launch with { Environment = environment };

        void AddPath(string key, string? value)
        {
            if (NormalizeProviderLocalPath(value) is { } path) environment[key] = path;
        }

        void Add(string key, string? value)
        {
            if (string.IsNullOrEmpty(value)) return;
            environment[key] = value;
            // On POSIX both spellings are real keys and different clients prefer different spellings.
            if (!OperatingSystem.IsWindows()) environment[key.ToLowerInvariant()] = value;
        }
    }
}
