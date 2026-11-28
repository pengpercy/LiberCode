using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Mcp;

/// <summary>
/// Zero-reflection, 100% NativeAOT JSON-RPC 2.0 MCP Server exposing LiberCode's
/// orchestration tools (orchestrator_capabilities, delegate_task, task_status, task_cancel,
/// lc_thread_list / lc_thread_read / lc_thread_fork) over stdio (--mcp-bridge) or in-process.
/// </summary>
public sealed class OrchestratorMcpServer
{
    private readonly IOrchestrationEngine _engine;
    private readonly DelegationCoordinator _delegations;
    private readonly Func<IReadOnlyList<ProviderInstanceInfo>> _providerCatalog;

    public OrchestratorMcpServer(
        IOrchestrationEngine engine,
        DelegationCoordinator delegations,
        Func<IReadOnlyList<ProviderInstanceInfo>> providerCatalog)
    {
        _engine = engine;
        _delegations = delegations;
        _providerCatalog = providerCatalog;
    }

    public async Task ServeStdioAsync(TextReader input, TextWriter output, CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested && await input.ReadLineAsync(ct) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var response = await HandleJsonRpcLineAsync(line, ct);
            if (response is not null)
            {
                await output.WriteLineAsync(response.AsMemory(), ct);
                await output.FlushAsync(ct);
            }
        }
    }

    public async Task<string?> HandleJsonRpcLineAsync(string jsonLine, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            var hasId = root.TryGetProperty("id", out var idElem);
            var idJson = hasId ? idElem.GetRawText() : "null";
            var method = root.TryGetProperty("method", out var m) ? m.GetString() : null;

            if (!hasId || method is null)
                return null; // Notification, no response required

            if (method == "initialize")
            {
                return BuildResult(idJson,
                    """{"protocolVersion":"2024-11-05","capabilities":{"tools":{}},"serverInfo":{"name":"libercode-orchestrator","version":"0.1.0"}}""");
            }

            if (method == "tools/list")
            {
                return BuildResult(idJson, BuildToolsListJson());
            }

            if (method == "tools/call" && root.TryGetProperty("params", out var p))
            {
                var toolName = p.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                var args = p.TryGetProperty("arguments", out var a) ? a : default;
                var textResult = await DispatchToolAsync(toolName, args, ct);
                var escaped = JsonEncodedText.Encode(textResult).ToString();
                return BuildResult(idJson, "{\"content\":[{\"type\":\"text\",\"text\":\"" + escaped + "\"}]}");
            }

            return BuildError(idJson, -32601, $"Method not found: {method}");
        }
        catch (Exception ex)
        {
            return BuildError("null", -32603, ex.Message);
        }
    }

    private async Task<string> DispatchToolAsync(string toolName, JsonElement args, CancellationToken ct)
    {
        switch (toolName)
        {
            case "orchestrator_capabilities":
            {
                var providers = _providerCatalog();
                var sb = new StringBuilder();
                sb.Append("{\"providers\":[");
                for (var i = 0; i < providers.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(JsonSerializer.Serialize(providers[i], LiberCodeJsonContext.Default.ProviderInstanceInfo));
                }
                sb.Append("]}");
                return sb.ToString();
            }

            case "delegate_task":
            {
                var parentId = GetString(args, "parentThreadId") ?? "root";
                var projectId = GetString(args, "projectId") ?? "libercode";
                var projectName = GetString(args, "projectName") ?? "LiberCode";
                var title = GetString(args, "title") ?? "Delegated Task";
                var prompt = GetString(args, "task") ?? string.Empty;
                var isolationStr = GetString(args, "isolation") ?? "shared";
                var isolation = string.Equals(isolationStr, "worktree", StringComparison.OrdinalIgnoreCase)
                    ? DelegationIsolation.Worktree
                    : DelegationIsolation.Shared;
                var repoRoot = GetString(args, "repoRoot");
                var modelId = GetString(args, "model") ?? "gpt-6.2-sol";
                var driverStr = GetString(args, "driver") ?? "Codex";
                var driver = Enum.TryParse<ProviderDriverKind>(driverStr, true, out var d) ? d : ProviderDriverKind.Codex;

                var selection = new ModelSelection(driver.ToString().ToLowerInvariant(), driver, modelId, "High");
                var rec = await _delegations.StartDelegationAsync(parentId, projectId, projectName, title, prompt, selection, isolation, repoRoot, ct);
                return "{\"taskId\":\"" + Esc(rec.TaskId) + "\",\"childThreadId\":\"" + Esc(rec.ChildThreadId) +
                       "\",\"state\":\"" + rec.State + "\",\"worktreePath\":" +
                       (rec.WorktreePath is null ? "null" : "\"" + Esc(rec.WorktreePath) + "\"") + "}";
            }

            case "task_status":
            {
                var taskId = GetString(args, "taskId") ?? string.Empty;
                var rec = _delegations.GetTask(taskId);
                if (rec is null)
                    return "{\"error\":\"Task not found\"}";
                return "{\"taskId\":\"" + Esc(rec.TaskId) + "\",\"childThreadId\":\"" + Esc(rec.ChildThreadId) +
                       "\",\"state\":\"" + rec.State + "\",\"summary\":" +
                       (rec.Summary is null ? "null" : "\"" + Esc(rec.Summary) + "\"") + "}";
            }

            case "task_cancel":
            {
                var taskId = GetString(args, "taskId") ?? string.Empty;
                var reason = GetString(args, "reason");
                var rec = _delegations.CancelTask(taskId, reason);
                return "{\"taskId\":\"" + Esc(rec.TaskId) + "\",\"state\":\"" + rec.State + "\"}";
            }

            case "lc_thread_list":
            case "t3_thread_list":
            {
                var list = _engine.ListThreads().ToList();
                return JsonSerializer.Serialize(list, LiberCodeJsonContext.Default.ListThreadRecord);
            }

            case "lc_thread_read":
            case "t3_thread_read":
            {
                var threadId = GetString(args, "threadId") ?? string.Empty;
                var thread = _engine.GetThread(threadId);
                return thread is null
                    ? "{\"error\":\"Thread not found\"}"
                    : JsonSerializer.Serialize(thread, LiberCodeJsonContext.Default.ThreadRecord);
            }

            default:
                return "{\"error\":\"Unknown tool: " + Esc(toolName) + "\"}";
        }
    }

    private static string? GetString(JsonElement elem, string prop) =>
        elem.ValueKind == JsonValueKind.Object && elem.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;

    private static string Esc(string value) => JsonEncodedText.Encode(value).ToString();

    private static string BuildResult(string idJson, string resultJson) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + idJson + ",\"result\":" + resultJson + "}";

    private static string BuildError(string idJson, int code, string message) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + idJson + ",\"error\":{\"code\":" + code + ",\"message\":\"" + Esc(message) + "\"}}";

    private static string BuildToolsListJson() =>
        """{"tools":[{"name":"orchestrator_capabilities","description":"List available LiberCode agent providers and models."},{"name":"delegate_task","description":"Delegate a task to a child agent thread with shared or git worktree isolation."},{"name":"task_status","description":"Read the current status and summary of a delegated task."},{"name":"task_cancel","description":"Cancel a running delegated task."},{"name":"lc_thread_list","description":"List LiberCode threads."},{"name":"lc_thread_read","description":"Read a LiberCode thread by id."}]}""";
}
