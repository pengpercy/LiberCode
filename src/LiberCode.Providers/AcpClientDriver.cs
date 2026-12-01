using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using ActivityKind = LiberCode.Contracts.ActivityKind;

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
        var psi = new ProcessStartInfo(request.Launch?.Executable ?? _executable)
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
        if (request.Launch is { } launch)
            launch.Apply(psi);
        else
            foreach (var arg in _baseArgs)
                psi.ArgumentList.Add(arg);

        Process? proc = null;
        string? startError = null;
        try
        {
            proc = Process.Start(ProviderSetup.WrapRemote(psi, request.Launch));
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
            using var stop = cancellationToken.Register(() => ProviderProcess.Stop(proc));
            var stderr = proc.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await SendJsonRpcAsync(proc.StandardInput, BuildInitializeRequest(1), cancellationToken);
                var initialized = await ReadResponseAsync(proc.StandardOutput, 1, cancellationToken);
                if (request.Attachments?.Any(item => item.IsImage) == true &&
                    (!initialized.TryGetProperty("agentCapabilities", out var caps) || !caps.TryGetProperty("promptCapabilities", out var promptCaps) ||
                     !promptCaps.TryGetProperty("image", out var image) || image.ValueKind != JsonValueKind.True))
                {
                    yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, "This agent does not accept image input.");
                    yield break;
                }
                await SendJsonRpcAsync(proc.StandardInput, BuildSessionNewRequest(2, request.WorkingDirectory, request.Orchestrator), cancellationToken);
                var session = await ReadResponseAsync(proc.StandardOutput, 2, cancellationToken);
                var sessionId = session.GetProperty("sessionId").GetString()
                    ?? throw new InvalidOperationException("ACP 未返回会话 ID。");
                var model = BuildModelRequest(session, sessionId, request.Selection.ModelId);
                if (model is not null)
                {
                    await SendJsonRpcAsync(proc.StandardInput, model, cancellationToken);
                    await ReadResponseAsync(proc.StandardOutput, 4, cancellationToken);
                }
                await SendJsonRpcAsync(proc.StandardInput, await ProviderAttachmentInput.AcpMessageAsync(request, sessionId, 3, cancellationToken), cancellationToken);

                while (await proc.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("method", out var method) &&
                        method.GetString() == "session/request_permission" && root.TryGetProperty("id", out var rpcId))
                    {
                        // The preflight approval authorizes launching the turn. ACP tool permissions remain scoped.
                        await SendJsonRpcAsync(proc.StandardInput,
                            "{\"jsonrpc\":\"2.0\",\"id\":" + rpcId.GetRawText() +
                            ",\"result\":{\"outcome\":{\"outcome\":\"cancelled\"}}}", cancellationToken);
                        continue;
                    }
                    var evt = ParseAcpNotificationLine(line);
                    if (evt is not null)
                        yield return evt;
                    if (root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var responseId) &&
                        responseId == 3 && (root.TryGetProperty("result", out _) || root.TryGetProperty("error", out _)))
                    {
                        yield return root.TryGetProperty("error", out var promptError)
                            ? new ProviderStreamEvent(ProviderStreamEventKind.Error, promptError.GetRawText())
                            : new ProviderStreamEvent(ProviderStreamEventKind.Completed, "");
                        yield break;
                    }
                }

                await proc.WaitForExitAsync(cancellationToken);
                var error = await stderr;
                yield return new ProviderStreamEvent(ProviderStreamEventKind.Error,
                    $"ACP 在返回提示结果前退出（{proc.ExitCode}）。{error.Trim()}");
            }
            finally
            {
                ProviderProcess.Stop(proc);
            }
        }
    }

    private static string? BuildModelRequest(JsonElement session, string sessionId, string modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId) || modelId == "default") return null;
        var identity = "\"sessionId\":" + JsonSerializer.Serialize(sessionId, LiberCodeJsonContext.Default.String);
        var model = JsonSerializer.Serialize(modelId, LiberCodeJsonContext.Default.String);
        if (session.TryGetProperty("configOptions", out var options) && options.ValueKind == JsonValueKind.Array)
        {
            foreach (var option in options.EnumerateArray())
            {
                if (!option.TryGetProperty("category", out var category) || category.GetString() != "model"
                    || !option.TryGetProperty("id", out var id)) continue;
                if (option.TryGetProperty("currentValue", out var value) && value.GetString() == modelId) return null;
                return "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"session/set_config_option\",\"params\":{" + identity
                    + ",\"configId\":" + id.GetRawText() + ",\"value\":" + model + "}}";
            }
        }
        if (session.TryGetProperty("models", out var catalog) && catalog.ValueKind == JsonValueKind.Object
            && (!catalog.TryGetProperty("currentModelId", out var current) || current.GetString() != modelId))
            return "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"session/set_model\",\"params\":{" + identity + ",\"modelId\":" + model + "}}";
        return null;
    }

    private static async Task<JsonElement> ReadResponseAsync(StreamReader reader, int expectedId, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number ||
                !id.TryGetInt32(out var responseId) || responseId != expectedId)
                continue;
            if (root.TryGetProperty("error", out var error))
                throw new InvalidOperationException(error.GetRawText());
            return root.GetProperty("result").Clone();
        }

        throw new InvalidOperationException("ACP 进程在握手完成前退出。");
    }

    private static async Task SendJsonRpcAsync(StreamWriter writer, string json, CancellationToken ct)
    {
        await writer.WriteLineAsync(json.AsMemory(), ct);
        await writer.FlushAsync(ct);
    }

    public static string BuildInitializeRequest(int id) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"initialize\",\"params\":{\"protocolVersion\":1,\"clientInfo\":{\"name\":\"LiberCode\",\"version\":\"0.1.0\"}}}";

    public static string BuildSessionNewRequest(int id, string cwd, ProviderOrchestrator? orchestrator = null)
    {
        var servers = orchestrator is null ? "[]" : "[{\"name\":\"libercode\"," + orchestrator.AsStdioJson()[1..^1] + ",\"env\":[]}]";
        return "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"session/new\",\"params\":{\"cwd\":" +
            ProviderOrchestrator.Encode(cwd) + ",\"mcpServers\":" + servers + "}}";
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
                    return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallStarted, title.GetString() ?? "tool", title.GetString(),
                        ActivityId: WorkField("toolCallId"), Activity: WorkKind());
                }

                if (kind == "tool_call_update" && update.TryGetProperty("status", out var status) &&
                    status.GetString() == "completed")
                {
                    return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallCompleted, WorkField("title") ?? "",
                        ActivityId: WorkField("toolCallId"), Activity: WorkKind());
                }

                string? WorkField(string name) => update.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
                    ? field.GetString() : null;

                ActivityKind? WorkKind() => WorkField("kind") switch
                {
                    "read" => ActivityKind.ReadOrSearch, "search" => ActivityKind.Search,
                    "edit" or "delete" or "move" => ActivityKind.FileEdit, "execute" => ActivityKind.Command,
                    null => null, _ => ActivityKind.Tool
                };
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
            [ProviderDriverKind.OpenCode] = new GenericCliStreamingDriver(ProviderDriverKind.OpenCode, "OpenCode", "opencode", OpenCodeArguments),
            [ProviderDriverKind.Grok] = new GenericCliStreamingDriver(ProviderDriverKind.Grok, "Grok", "grok", r => ["-p", r.Prompt]),
            [ProviderDriverKind.Kiro] = new GenericCliStreamingDriver(ProviderDriverKind.Kiro, "Kiro", "kiro-cli", r => ["chat", "--no-interactive", r.Prompt]),
            [ProviderDriverKind.Fx] = new GenericCliStreamingDriver(ProviderDriverKind.Fx, "Fx", "fx", r => [r.Prompt]),
            [ProviderDriverKind.Pi] = new GenericCliStreamingDriver(ProviderDriverKind.Pi, "Pi", "pi", PiArguments),
            [ProviderDriverKind.Muse] = new GenericCliStreamingDriver(ProviderDriverKind.Muse, "Muse", "muse", r => [r.Prompt])
        };
    }

    private static IReadOnlyList<string> OpenCodeArguments(ProviderTurnRequest request)
    {
        var args = new List<string> { "run", "--model", request.Selection.ModelId };
        if (request.Configuration?.ServerUrl is { Length: > 0 } url)
            args.AddRange(["--attach", url]);
        if (request.Command is { } command)
            args.AddRange(["--command", command]);
        foreach (var file in request.Attachments ?? [])
            args.AddRange(["--file", file.FilePath]);
        args.AddRange(["--", request.Command is null ? request.Prompt : request.CommandArguments ?? ""]);
        return args;
    }

    private static IReadOnlyList<string> PiArguments(ProviderTurnRequest request)
    {
        var id = request.Selection.ModelId.Split('/', 2);
        var args = new List<string>();
        if (id.Length == 2) args.AddRange(["--provider", id[0]]);
        args.AddRange(["--model", id[^1], "-p", "--"]);
        foreach (var file in request.Attachments ?? [])
            args.Add("@" + file.FilePath);
        // Pi interprets any positional argument beginning with @ as an attachment path.
        if (request.Prompt.Length > 0) args.Add(request.Prompt.StartsWith('@') ? " " + request.Prompt : request.Prompt);
        return args;
    }

    public IReadOnlyCollection<ProviderDriverKind> RegisteredDrivers => _drivers.Keys;

    public IStreamingProviderDriver? Resolve(ProviderDriverKind kind) =>
        _drivers.TryGetValue(kind, out var driver) ? driver : null;
}
