using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

/// <summary>
/// Standard Agent Client Protocol (ACP) JSON-RPC 2.0 over stdio driver.
/// Supports Antigravity (agy) and any custom ACP-compliant agent in the ACP Registry.
/// </summary>
public sealed class AcpClientDriver : IStreamingProviderDriver
{
    private readonly string _executable;
    private readonly IReadOnlyList<string> _baseArgs;

    public ProviderDriverKind Kind { get; }
    public string DisplayName { get; }

    public AcpClientDriver(
        ProviderDriverKind kind = ProviderDriverKind.Antigravity,
        string displayName = "Antigravity",
        string executable = "agy",
        IReadOnlyList<string>? baseArgs = null)
    {
        Kind = kind;
        DisplayName = displayName;
        _executable = executable;
        _baseArgs = baseArgs ?? ["acp"];
    }

    public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(BuiltInProviderCatalog.GetDefaultInstances().First(p => p.Driver == Kind));

    public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(
        ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo(_executable)
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in _baseArgs)
            psi.ArgumentList.Add(arg);

        Process? proc = null;
        string? startError = null;
        try
        {
            proc = Process.Start(psi);
        }
        catch (Exception ex)
        {
            startError = $"无法启动 `{_executable}` ACP 进程：{ex.Message}";
        }

        if (startError is not null)
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, startError);
            yield break;
        }

        if (proc is null)
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, $"无法启动 `{_executable}` ACP 进程。");
            yield break;
        }

        using (proc)
        {
            // 1. initialize
            await SendJsonRpcAsync(proc.StandardInput, BuildInitializeRequest(1), cancellationToken);
            // 2. session/new
            await SendJsonRpcAsync(proc.StandardInput, BuildSessionNewRequest(2, request.WorkingDirectory), cancellationToken);
            // 3. session/prompt
            await SendJsonRpcAsync(proc.StandardInput, BuildSessionPromptRequest(3, request.Prompt), cancellationToken);
            proc.StandardInput.Close();

            while (await proc.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var evt = ParseAcpNotificationLine(line);
                if (evt is not null)
                    yield return evt;
            }

            await proc.WaitForExitAsync(cancellationToken);
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Completed, string.Empty);
        }
    }

    private static async Task SendJsonRpcAsync(StreamWriter writer, string json, CancellationToken ct)
    {
        await writer.WriteLineAsync(json.AsMemory(), ct);
        await writer.FlushAsync(ct);
    }

    public static string BuildInitializeRequest(int id) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"initialize\",\"params\":{\"protocolVersion\":1,\"clientInfo\":{\"name\":\"LiberCode\",\"version\":\"0.1.0\"}}}";

    public static string BuildSessionNewRequest(int id, string cwd)
    {
        var escaped = JsonEncodedText.Encode(cwd).ToString();
        return "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"session/new\",\"params\":{\"cwd\":\"" + escaped + "\"}}";
    }

    public static string BuildSessionPromptRequest(int id, string prompt)
    {
        var escaped = JsonEncodedText.Encode(prompt).ToString();
        return "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"session/prompt\",\"params\":{\"prompt\":[{\"type\":\"text\",\"text\":\"" + escaped + "\"}]}}";
    }

    public static ProviderStreamEvent? ParseAcpNotificationLine(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;

            if (root.TryGetProperty("method", out var methodProp) && methodProp.GetString() == "session/update" &&
                root.TryGetProperty("params", out var p) &&
                p.TryGetProperty("update", out var update) &&
                update.TryGetProperty("sessionUpdate", out var kindProp))
            {
                var kind = kindProp.GetString();
                if (kind == "agent_message_chunk" &&
                    update.TryGetProperty("content", out var content) &&
                    content.TryGetProperty("text", out var txt))
                {
                    return new ProviderStreamEvent(ProviderStreamEventKind.TextDelta, txt.GetString() ?? string.Empty);
                }

                if (kind == "agent_thought_chunk" &&
                    update.TryGetProperty("content", out var thought) &&
                    thought.TryGetProperty("text", out var ttxt))
                {
                    return new ProviderStreamEvent(ProviderStreamEventKind.ReasoningDelta, ttxt.GetString() ?? string.Empty);
                }

                if (kind == "tool_call" && update.TryGetProperty("title", out var title))
                {
                    return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallStarted, title.GetString() ?? "tool", title.GetString());
                }

                if (kind == "tool_call_update" && update.TryGetProperty("status", out var status) &&
                    status.GetString() == "completed")
                {
                    var t = update.TryGetProperty("title", out var t2) ? t2.GetString() ?? "tool" : "tool";
                    return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallCompleted, t, t);
                }
            }

            if (root.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var errMsg))
            {
                return new ProviderStreamEvent(ProviderStreamEventKind.Error, errMsg.GetString() ?? "ACP error");
            }
        }
        catch (JsonException) { }
        return null;
    }
}

public sealed class ProviderRouter
{
    private readonly Dictionary<ProviderDriverKind, IStreamingProviderDriver> _drivers;

    public ProviderRouter()
    {
        _drivers = new Dictionary<ProviderDriverKind, IStreamingProviderDriver>
        {
            [ProviderDriverKind.Claude] = new ClaudeCliDriver(),
            [ProviderDriverKind.Codex] = new CodexCliDriver(),
            [ProviderDriverKind.Antigravity] = new AcpClientDriver(ProviderDriverKind.Antigravity, "Antigravity", "agy", ["acp"]),
            [ProviderDriverKind.AcpRegistry] = new AcpClientDriver(ProviderDriverKind.AcpRegistry, "ACP Registry", "acp-agent", []),
            [ProviderDriverKind.Cursor] = new GenericCliStreamingDriver(ProviderDriverKind.Cursor, "Cursor", "cursor-agent", r => ["--print", r.Prompt]),
            [ProviderDriverKind.OpenCode] = new GenericCliStreamingDriver(ProviderDriverKind.OpenCode, "OpenCode", "opencode", r => ["run", r.Prompt]),
            [ProviderDriverKind.Grok] = new GenericCliStreamingDriver(ProviderDriverKind.Grok, "Grok", "grok", r => ["-p", r.Prompt]),
            [ProviderDriverKind.Kiro] = new GenericCliStreamingDriver(ProviderDriverKind.Kiro, "Kiro", "kiro-cli", r => ["chat", "--no-interactive", r.Prompt]),
            [ProviderDriverKind.Fx] = new GenericCliStreamingDriver(ProviderDriverKind.Fx, "Fx", "fx-agent", r => [r.Prompt]),
            [ProviderDriverKind.Pi] = new GenericCliStreamingDriver(ProviderDriverKind.Pi, "Pi", "pi", r => ["-p", r.Prompt]),
            [ProviderDriverKind.Muse] = new GenericCliStreamingDriver(ProviderDriverKind.Muse, "Muse", "muse", r => [r.Prompt])
        };
    }

    public IReadOnlyCollection<ProviderDriverKind> RegisteredDrivers => _drivers.Keys;

    public IStreamingProviderDriver? Resolve(ProviderDriverKind kind) =>
        _drivers.TryGetValue(kind, out var driver) ? driver : null;
}
