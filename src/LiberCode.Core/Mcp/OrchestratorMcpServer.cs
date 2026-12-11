using System.Globalization;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Mcp;

public sealed record OrchestratorScope(ThreadRecord Parent, string RunId, string Directory);

/// <summary>Model-facing orchestration tools bound to one host-owned provider run.</summary>
public sealed partial class OrchestratorMcpServer(IOrchestrationEngine engine, DelegationCoordinator delegations,
    Func<IReadOnlyList<ProviderInstanceInfo>> providerCatalog, OrchestratorScope scope, ThreadCommunicationTools? communication = null,
    IReadOnlyList<ModelFavorite>? modelFavorites = null)
{
    private const int CatalogModelLimit = 8;
    private readonly HashSet<ModelFavorite> _catalogFavorites = (modelFavorites ?? []).ToHashSet();

    public Task ServeStdioAsync(TextReader input, TextWriter output, CancellationToken ct = default) =>
        ServeStdioAsync(input, output, HandleJsonRpcLineAsync, ct);

    internal static async Task ServeStdioAsync(TextReader input, TextWriter output,
        Func<string, CancellationToken, Task<string?>> handle, CancellationToken ct)
    {
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var writeGate = new SemaphoreSlim(1);
        var token = connection.Token;
        var pending = new List<Task>();
        try
        {
            while (await input.ReadLineAsync(token) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                pending.RemoveAll(task => task.IsCompletedSuccessfully);
                pending.Add(RespondAsync(line));
            }
        }
        finally
        {
            connection.Cancel();
            await Task.WhenAll(pending);
        }

        async Task RespondAsync(string line)
        {
            try
            {
                if (await handle(line, token) is not { } response) return;
                await writeGate.WaitAsync(token);
                try
                {
                    await output.WriteLineAsync(response.AsMemory(), token);
                    await output.FlushAsync(token);
                }
                finally { writeGate.Release(); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (IOException) { connection.Cancel(); }
        }
    }

    public async Task<string?> HandleJsonRpcLineAsync(string jsonLine, CancellationToken ct = default)
    {
        var id = "null";
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var identity)) return null;
            id = identity.GetRawText();
            ct.ThrowIfCancellationRequested();
            var method = Text(root, "method");
            if (method is "initialize" or "ping" or "tools/list") return Describe(root, IncludesCommunication);
            if (method != "tools/call") return Error(id, -32601, $"Method not found: {method}");
            var parameters = Field(root, "params");
            try
            {
                var content = await DispatchAsync(Text(parameters, "name") ?? "", Field(parameters, "arguments"), ct);
                return Result(id, "{\"content\":[{\"type\":\"text\",\"text\":" + Quote(content) + "}]}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or JsonException)
            {
                return ToolError(id, ex.Message);
            }
            catch (Exception)
            {
                return ToolError(id, "Tool execution failed due to an internal server error.");
            }
        }
        catch (JsonException) { return Error(id, -32700, "Invalid JSON-RPC request."); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return Error(id, -32603, "Internal error"); }
    }

    private static string ToolError(string id, string message) =>
        Result(id, "{\"isError\":true,\"content\":[{\"type\":\"text\",\"text\":" + Quote(BoundPublicError(message)) + "}]}");

    private static string BoundPublicError(string message)
    {
        const int limit = 1000;
        if (message.Length <= limit) return message;
        var length = 0;
        var count = 0;
        foreach (var rune in message.EnumerateRunes())
        {
            if (count++ == limit) return message[..length];
            length += rune.Utf16SequenceLength;
        }
        return message;
    }

    private IReadOnlyList<ProviderInstanceInfo> ReadProviderCatalog()
    {
        try { return providerCatalog(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or JsonException)
        {
            // Catalog implementation errors are not authored tool rejections.
            throw new IOException("Could not read the configured provider catalog.", ex);
        }
    }

    internal bool IncludesCommunication => communication is not null;

    internal static string? Describe(JsonElement root, bool includeCommunication = false)
    {
        if (Field(root, "id") is not { ValueKind: JsonValueKind.Number or JsonValueKind.String } identity) return null;
        var id = identity.GetRawText();
        var method = Text(root, "method");
        if (method == "initialize")
            return Result(id, """{"protocolVersion":"2024-11-05","capabilities":{"tools":{}},"serverInfo":{"name":"libercode-orchestrator","version":"0.1.0"}}""");
        if (method == "ping") return Result(id, "{}");
        if (method == "tools/list") return Result(id, (includeCommunication ? Tools[..^2] + "," + ThreadTools + "]}" : Tools).ReplaceLineEndings(""));
        return Error(id, -32601, "No authorized LiberCode turn.");
    }

    private async Task<string> DispatchAsync(string name, JsonElement args, CancellationToken ct)
    {
        switch (name)
        {
            case "orchestrator_capabilities":
                return ReadCapabilities(args);
            case "delegate_task":
                return await DelegateAsync(args, ct);
            case "task_status":
                return FormatTask(OwnedTask(args));
            case "task_cancel":
                var task = OwnedTask(args);
                return FormatTask(delegations.Cancel(task.TaskId, Text(args, "reason")));
            case "t3_thread_list" or "t3_thread_read" or "t3_thread_send" or "t3_thread_wait" when communication is not null:
                return await DispatchThreadToolAsync(name, args, ct);
            case "lc_thread_list":
            case "t3_thread_list":
                var threads = new[] { scope.Parent.ThreadId }.Concat(delegations.ListByParent(scope.Parent.ThreadId)
                    .Select(task => task.ChildThreadId).OfType<string>()).Select(engine.GetThread).OfType<ThreadRecord>().ToList();
                return JsonSerializer.Serialize(threads, LiberCodeJsonContext.Default.ListThreadRecord);
            case "lc_thread_read":
            case "t3_thread_read":
                var id = Text(args, "threadId") ?? throw new ArgumentException("threadId is required.");
                if (id != scope.Parent.ThreadId && delegations.FindByChild(id)?.ParentThreadId != scope.Parent.ThreadId)
                    throw new InvalidOperationException("The thread is outside this run's delegation scope.");
                return JsonSerializer.Serialize(engine.GetThread(id) ?? throw new KeyNotFoundException("Thread not found."),
                    LiberCodeJsonContext.Default.ThreadRecord);
            default:
                throw new ArgumentException($"Unknown tool: {name}");
        }
    }

    private async Task<string> DelegateAsync(JsonElement args, CancellationToken ct)
    {
        var prompt = Text(args, "task");
        if (string.IsNullOrWhiteSpace(prompt)) throw new ArgumentException("task is required.");
        var mode = Text(args, "mode") ?? "async";
        if (mode is not ("async" or "wait")) throw new ArgumentException("mode must be async or wait.");
        var isolation = Text(args, "isolation") switch
        {
            "worktree" => DelegationIsolation.Worktree, null or "shared" => DelegationIsolation.Shared,
            _ => throw new ArgumentException("isolation must be shared or worktree.")
        };
        if (Text(args, "parentThreadId") is { } requestedParent && requestedParent != scope.Parent.ThreadId)
            throw new InvalidOperationException("Only the current provider run can create children.");
        var role = Text(args, "role");
        if (role is not null and not ("implementation" or "research" or "review" or "design" or "test" or "general"))
            throw new ArgumentException("Unknown delegated task role.");
        var title = (Text(args, "title") ?? prompt).Split('\n', 2)[0].Trim();
        if (title.Length > 100) title = title[..100];
        var selection = ResolveSelection(args);
        var runtime = ReadMode(Text(args, "runtimeMode"), scope.Parent.RuntimeMode);
        var interaction = ReadMode(Text(args, "interactionMode"), scope.Parent.InteractionMode);
        var receipt = Text(args, "clientRequestId");
        if (receipt?.Length > 200) throw new ArgumentException("clientRequestId is too long.");
        ct.ThrowIfCancellationRequested();
        var record = delegations.Start(new(scope.Parent, scope.RunId, scope.Directory, selection,
            role is not null and not "general" ? $"Act as the {role} sub-agent for this task.\n\n{prompt}" : prompt,
            title.Length > 0 ? title : "Delegated task", isolation, runtime, interaction, receipt, mode == "async"));
        if (mode == "async") return FormatTask(delegations.GetTask(record.TaskId)!);
        var wait = Field(args, "timeoutMs");
        var delay = wait.ValueKind == JsonValueKind.Number && wait.TryGetDouble(out var ms) && double.IsFinite(ms)
            ? Math.Clamp(ms, 1, 45000) : 45000;
        try
        {
            var result = await delegations.WaitAsync(record.TaskId, TimeSpan.FromMilliseconds(delay), ct);
            if (result.Task.IsActive) delegations.EnableWake(record.TaskId);
            return FormatTask(delegations.GetTask(record.TaskId)!, result.TimedOut);
        }
        catch (OperationCanceledException)
        {
            // The MCP call ended. The host still owns the child and will deliver its result.
            delegations.EnableWake(record.TaskId);
            throw;
        }
    }

    private ModelSelection ResolveSelection(JsonElement args)
    {
        var target = Field(args, "target");
        using var decoded = target.ValueKind == JsonValueKind.String ? JsonDocument.Parse(target.GetString()!) : null;
        if (decoded is not null) target = decoded.RootElement;
        if (Text(target, "environmentId") is { Length: > 0 })
            throw new InvalidOperationException("Linked environments are unavailable for this host.");
        if (Text(target, "projectId") is { } project && project != scope.Parent.ProjectId)
            throw new InvalidOperationException("A local child must use the parent project.");
        var parent = scope.Parent.Selection;
        var providerId = Text(target, "providerInstanceId");
        var driver = Text(target, "driverKind") ?? Text(args, "driver");
        var requestedModel = Text(target, "model") ?? Text(args, "model");
        var providers = ReadProviderCatalog();
        var provider = providerId is not null ? providers.FirstOrDefault(item => item.InstanceId == providerId)
            : driver is not null && (Enum.TryParse<ProviderDriverKind>(driver, true, out var kind) ||
                driver == "claudeAgent" && (kind = ProviderDriverKind.Claude) == ProviderDriverKind.Claude)
                ? providers.FirstOrDefault(item => item.Driver == kind && item.InstanceId == parent.InstanceId)
                    ?? providers.FirstOrDefault(item => item.Driver == kind && item.IsAvailable)
                : driver is null ? providers.FirstOrDefault(item => item.InstanceId == parent.InstanceId) : null;
        if (provider is null) throw new InvalidOperationException("The requested provider is not configured. Use orchestrator_capabilities first.");
        if (!provider.IsAvailable && provider.InstanceId != parent.InstanceId)
            throw new InvalidOperationException("The requested provider is unavailable.");
        if (provider.Configuration?.RemoteHost is { Length: > 0 })
            throw new InvalidOperationException("An SSH provider cannot run a local child checkout.");
        if (Field(target, "options") is { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) })
            throw new InvalidOperationException("Provider-specific options are unavailable for delegated runs.");
        // Only advertise a restricted child when its adapter can enforce that restriction.
        var runtime = ReadMode(Text(args, "runtimeMode"), scope.Parent.RuntimeMode);
        var interaction = ReadMode(Text(args, "interactionMode"), scope.Parent.InteractionMode);
        if ((runtime != RuntimeMode.FullAccess || interaction == InteractionMode.Plan) &&
            provider.Driver is not (ProviderDriverKind.Codex or ProviderDriverKind.Claude))
            throw new InvalidOperationException("This provider cannot enforce the requested delegated permission mode.");
        if ((runtime != RuntimeMode.FullAccess || interaction == InteractionMode.Plan) &&
            provider.Configuration?.LaunchArguments is { Length: > 0 })
            throw new InvalidOperationException("Restricted delegation requires a provider without custom launch arguments.");
        var model = requestedModel ?? (provider.InstanceId == parent.InstanceId ? parent.ModelId : provider.Models.FirstOrDefault()?.Id);
        var descriptor = provider.Models.FirstOrDefault(item => item.Id == model);
        if (model is null || descriptor is null && (provider.InstanceId != parent.InstanceId || model != parent.ModelId))
            throw new InvalidOperationException("The requested model is unavailable for that provider.");
        return new(provider.InstanceId, provider.Driver, model,
            provider.InstanceId == parent.InstanceId && model == parent.ModelId ? parent.Effort : descriptor?.DefaultEffort ?? "");
    }

    private DelegatedTaskRecord OwnedTask(JsonElement args)
    {
        var id = Text(args, "taskId") ?? throw new ArgumentException("taskId is required.");
        if (delegations.GetTask(id) is not { } task || task.ParentThreadId != scope.Parent.ThreadId)
            throw new KeyNotFoundException("Task not found in the current thread.");
        return task;
    }

    private string FormatTask(DelegatedTaskRecord task, bool timedOut = false)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            var state = task.State.ToString().ToLowerInvariant();
            var children = task.ChildThreadId is { } child && delegations.ListByParent(child).Any(item => item.IsActive);
            json.WriteStartObject();
            json.WriteString("taskId", task.TaskId);
            json.WriteString("childThreadId", task.ChildThreadId);
            json.WriteString("childRunId", task.IsNative ? null : task.TaskId);
            json.WriteString("childNodeId", task.TaskId);
            json.WriteString("status", state);
            json.WriteString("state", task.State.ToString());
            json.WriteString("workState", children ? "waiting_for_children" : task.IsActive ? "working" : "result_available");
            json.WriteBoolean("hasPendingChildRuns", children);
            json.WriteString("latestTerminalRunId", task.IsActive || task.IsNative ? null : task.TaskId);
            json.WriteString("latestTerminalStatus", task.IsActive ? null : state);
            json.WriteString("latestTerminalSummary", task.IsActive ? null : task.Summary);
            json.WriteNull("latestTerminalResultContextTransferId");
            json.WriteNull("resultContextTransferId");
            json.WriteString("providerInstanceId", task.Selection.InstanceId);
            json.WriteString("model", task.Selection.ModelId);
            json.WriteString("summary", task.Summary);
            json.WriteString("worktreePath", task.WorktreePath);
            json.WriteBoolean("hasPendingQuestion", false);
            if (task.PendingApprovalId is { } approval)
            {
                json.WriteStartObject("pendingApproval");
                json.WriteString("requestId", approval);
                json.WriteString("kind", "approval_request");
                json.WriteString("runId", task.TaskId);
                json.WriteEndObject();
            }
            else json.WriteNull("pendingApproval");
            json.WriteBoolean("waitTimedOut", timedOut);
            if (task.IsActive && task.WakeParent)
                json.WriteString("next", "Completion wakes this thread. Continue other work and end your turn when none is left.");
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private string ReadCapabilities(JsonElement args)
    {
        var value = Field(args, "search");
        if (value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.String))
            throw new ArgumentException("The capability search must be a string.");
        var search = value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        if (search.Length > 256) throw new ArgumentException("The capability search exceeds 256 characters.");
        var terms = FoldCatalogText(search).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("providers");
            foreach (var provider in ReadProviderCatalog())
            {
                var providerNames = FoldCatalogText(string.Join(' ', provider.InstanceId, provider.DisplayName,
                    ModelPickerSearch.DriverId(provider.Driver)));
                var providerOnly = AllTermsIn(providerNames);
                IReadOnlyList<ModelDescriptor> visible;
                int omitted;
                if (providerOnly)
                {
                    visible = CatalogOverview(provider);
                    omitted = provider.Models.Count - visible.Count;
                }
                else
                {
                    bool Matches(ModelDescriptor model)
                    {
                        var modelText = FoldCatalogText(string.Join(' ', model.Id, model.Label,
                            model.ShortName, model.SubProvider, string.Join(' ', model.Aliases ?? [])));
                        return AllTermsIn(providerNames + " " + modelText);
                    }
                    var matches = provider.Models.Where(Matches).ToArray();
                    visible = matches.Take(CatalogModelLimit).ToArray();
                    omitted = matches.Length - visible.Count;
                }
                var payload = JsonSerializer.SerializeToElement(provider with { Models = visible, Configuration = null },
                    LiberCodeJsonContext.Default.ProviderInstanceInfo);
                writer.WriteStartObject();
                foreach (var property in payload.EnumerateObject())
                {
                    if (property.NameEquals("models")) WriteCapabilityModels(writer, property.Value, visible);
                    else property.WriteTo(writer);
                }
                if (omitted > 0) writer.WriteNumber("omittedModels", omitted);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteStartObject("features");
            writer.WriteBoolean("shared", true);
            writer.WriteBoolean("worktree", true);
            writer.WriteBoolean("linkedEnvironments", false);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());

        bool AllTermsIn(string fields) => terms.All(term => fields.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    private IReadOnlyList<ModelDescriptor> CatalogOverview(ProviderInstanceInfo provider)
    {
        var parent = scope.Parent.Selection;
        var head = provider.Models.Where(model => !model.IsLegacy).DistinctBy(model => model.Id, StringComparer.Ordinal)
            .Take(CatalogModelLimit).Select(model => model.Id).ToHashSet(StringComparer.Ordinal);
        return provider.Models.Where(model => head.Contains(model.Id) ||
            ModelFavoriteCatalog.IsFavorite(_catalogFavorites, provider, model) ||
            provider.InstanceId == parent.InstanceId && provider.Driver == parent.Driver && model.Id == parent.ModelId)
            .DistinctBy(model => model.Id, StringComparer.Ordinal).ToArray();
    }

    private static void WriteCapabilityModels(Utf8JsonWriter writer, JsonElement serialized,
        IReadOnlyList<ModelDescriptor> descriptors)
    {
        writer.WriteStartArray("models");
        var index = 0;
        foreach (var model in serialized.EnumerateArray())
        {
            var descriptor = descriptors[index++];
            writer.WriteStartObject();
            foreach (var property in model.EnumerateObject()) property.WriteTo(writer);
            writer.WriteStartArray("options");
            var effort = descriptor.EffortLevels.Where(level => !string.IsNullOrWhiteSpace(level))
                .Distinct(StringComparer.Ordinal).ToArray();
            if (effort.Length != 0)
            {
                // These are catalog metadata. The separate delegation input
                // must not infer support for arbitrary provider options.
                writer.WriteStartObject();
                writer.WriteString("id", "effort");
                writer.WriteStartArray("values");
                foreach (var level in effort) writer.WriteStringValue(level);
                writer.WriteEndArray();
                if (effort.Contains(descriptor.DefaultEffort, StringComparer.Ordinal))
                    writer.WriteString("default", descriptor.DefaultEffort);
                writer.WriteEndObject();
            }
            if (descriptor.SupportsFastMode)
            {
                writer.WriteStartObject();
                writer.WriteString("id", "fastMode");
                writer.WriteStartArray("values");
                writer.WriteBooleanValue(false);
                writer.WriteBooleanValue(true);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static string FoldCatalogText(string value)
    {
        string decomposed;
        try { decomposed = value.Normalize(NormalizationForm.FormD); }
        catch (ArgumentException) { decomposed = value; } // tolerate an incomplete provider label
        var folded = new StringBuilder(decomposed.Length);
        foreach (var rune in decomposed.EnumerateRunes())
            if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.NonSpacingMark or
                UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
                folded.Append(rune);
        return folded.ToString();
    }

    private static T ReadMode<T>(string? value, T inherited) where T : struct, Enum => value is null or "inherit" ? inherited
        : Enum.GetNames<T>().Any(name => name.Equals(value.Replace("-", ""), StringComparison.OrdinalIgnoreCase)) &&
            Enum.TryParse<T>(value.Replace("-", ""), true, out var mode) ? mode : throw new ArgumentException("Unknown mode.");

    private static JsonElement Field(JsonElement elem, string prop) =>
        elem.ValueKind == JsonValueKind.Object && elem.TryGetProperty(prop, out var item) ? item : default;
    private static string? Text(JsonElement elem, string prop) => Field(elem, prop) is { ValueKind: JsonValueKind.String } item ? item.GetString() : null;
    private static string Quote(string value) => JsonSerializer.Serialize(value, LiberCodeJsonContext.Default.String);
    private static string Result(string id, string body) => "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":" + body + "}";
    private static string Error(string id, int code, string message) => "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"error\":{\"code\":" + code + ",\"message\":" + Quote(BoundPublicError(message)) + "}}";

    private const string ThreadTools = """
        {"name":"t3_thread_list","description":"Find existing conversations. Defaults to the current project.","inputSchema":{"type":"object","properties":{"maxResponseBytes":{"type":"integer","minimum":4096,"maximum":30000},"projectId":{"type":"string"},"allProjects":{"type":"boolean"},"snoozed":{"type":"boolean"},"titleContains":{"type":"string"},"statuses":{"type":"array","items":{"type":"string"}},"includeSubagents":{"type":"boolean"},"settled":{"type":"boolean"},"cursor":{"type":"integer"},"limit":{"type":"integer"}}}},
        {"name":"t3_thread_read","description":"Read messages newest first by default. For earlier messages, pass earlierPosition as beforePosition; for newer messages use afterPosition. Both cursors exclude that position.","inputSchema":{"type":"object","required":["threadId"],"properties":{"threadId":{"type":"string"},"afterPosition":{"type":"integer"},"beforePosition":{"type":"integer"},"limit":{"type":"integer"},"itemId":{"type":"string"},"textOffset":{"type":"integer"},"maxCharsPerItem":{"type":"integer"}}}},
        {"name":"t3_thread_send","description":"Send a message to an existing conversation using its model and permissions. Auto starts idle targets and queues busy ones. Restart interrupts an active target. To reply, send to the source thread ID.","inputSchema":{"type":"object","required":["threadId","message"],"properties":{"threadId":{"type":"string"},"message":{"type":"string"},"mode":{"enum":["auto","queue","restart"]},"freshContext":{"type":"boolean"},"clientRequestId":{"type":"string"}}}},
        {"name":"t3_thread_wait","description":"Wait up to 45 seconds for the runId returned by t3_thread_send. A timeout leaves the target running.","inputSchema":{"type":"object","required":["threadId"],"properties":{"threadId":{"type":"string"},"runId":{"type":"string"},"timeoutMs":{"type":"integer"}}}}
        """;

    private const string Tools = """
        {"tools":[
          {"name":"orchestrator_capabilities","description":"List configured providers and a short model overview. Use search to find models not shown.","inputSchema":{"type":"object","properties":{"search":{"type":"string","maxLength":256}}}},
          {"name":"delegate_task","description":"Start a child agent in this thread's project. Async completion wakes this thread. Wait only when the current turn needs the result.","inputSchema":{"type":"object","required":["task"],"properties":{"task":{"type":"string"},"title":{"type":"string"},"role":{"type":"string","enum":["implementation","research","review","design","test","general"]},"target":{"type":"object","properties":{"providerInstanceId":{"type":"string"},"model":{"type":"string"}}},"clientRequestId":{"type":"string"},"mode":{"enum":["async","wait"]},"timeoutMs":{"type":"number","maximum":45000},"isolation":{"enum":["shared","worktree"]},"runtimeMode":{"enum":["inherit","approval-required","auto-accept-edits","auto","full-access"]},"interactionMode":{"enum":["inherit","default","plan"]}}}},
          {"name":"task_status","description":"Read a child agent's task status.","inputSchema":{"type":"object","required":["taskId"],"properties":{"taskId":{"type":"string"}}}},
          {"name":"task_cancel","description":"Stop a delegated child and its descendants.","inputSchema":{"type":"object","required":["taskId"],"properties":{"taskId":{"type":"string"},"reason":{"type":"string"}}}},
          {"name":"lc_thread_list","description":"List this thread and its delegated children.","inputSchema":{"type":"object","properties":{}}},
          {"name":"lc_thread_read","description":"Read this thread or its delegated child.","inputSchema":{"type":"object","required":["threadId"],"properties":{"threadId":{"type":"string"}}}}
        ]}
        """;
}
