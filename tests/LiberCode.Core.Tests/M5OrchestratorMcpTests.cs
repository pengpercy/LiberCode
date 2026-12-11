using System.Diagnostics;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Mcp;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class M5OrchestratorMcpTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"libercode-m5-{Guid.NewGuid():N}");

    public M5OrchestratorMcpTests() => Directory.CreateDirectory(_tempDir);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublicMcpRejectionsAreBoundedWithoutSplittingUnicode(bool tool)
    {
        var (engine, parent, _) = CreateParent();
        using var coordinator = new DelegationCoordinator(engine, (_, _) =>
            Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, "unused")));
        var server = new OrchestratorMcpServer(engine, coordinator, () => [], new(parent, "offline-fixture", _tempDir));
        var unknown = string.Concat(Enumerable.Repeat("🙂", 1100));
        var request = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", id = 42, method = tool ? "tools/call" : unknown,
            @params = new { name = unknown, arguments = new { } }
        });
        using var reply = JsonDocument.Parse((await server.HandleJsonRpcLineAsync(request))!);
        var message = tool
            ? reply.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()
            : reply.RootElement.GetProperty("error").GetProperty("message").GetString();
        var prefix = tool ? "Unknown tool: " : "Method not found: ";
        var expected = prefix + string.Concat(Enumerable.Repeat("🙂", 1000 - prefix.Length));
        Assert.True(message == expected, "Public MCP rejections are bounded at whole Unicode scalars.");
    }

    [Fact]
    public async Task UnexpectedCatalogFailureDoesNotBecomeAPublicMcpRejectionDetail()
    {
        var (engine, parent, _) = CreateParent();
        using var coordinator = new DelegationCoordinator(engine, (_, _) =>
            Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, "unused")));
        var server = new OrchestratorMcpServer(engine, coordinator,
            () => throw new InvalidOperationException("fixture-only internal diagnostic"),
            new(parent, "offline-fixture", _tempDir));
        using var reply = JsonDocument.Parse((await server.HandleJsonRpcLineAsync(
            """{"id":42,"method":"tools/call","params":{"name":"orchestrator_capabilities","arguments":{}}}"""))!);
        var result = reply.RootElement.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Equal("Tool execution failed due to an internal server error.",
            result.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task OrchestratorToolsDispatchAndCancelThroughHostPipe()
    {
        var (engine, parent, selection) = CreateParent();
        var entered = new TaskCompletionSource<DelegationExecution>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var coordinator = new DelegationCoordinator(engine, async (execution, ct) =>
        {
            entered.TrySetResult(execution);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new(DelegatedTaskState.Completed, "done");
        });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var mcp = CreateServer(engine, parent, selection, coordinator);
        using var host = new OrchestratorPipe(mcp, deadline.Token);
        using var client = new System.IO.Pipes.NamedPipeClientStream(".", host.Name, System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(deadline.Token);
        using var input = new StreamReader(client, leaveOpen: true);
        using var output = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };

        async Task<string> ExchangeAsync(string line)
        {
            await output.WriteLineAsync(line.AsMemory(), deadline.Token);
            return (await input.ReadLineAsync(deadline.Token))!;
        }

        Assert.Contains("libercode-orchestrator", await ExchangeAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}"""));
        Assert.Contains("orchestrator_capabilities", await ExchangeAsync(
            """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}"""));
        const string dispatch = """
            {"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"delegate_task","arguments":{"title":"Child Worker","task":"Summarize the test folder","mode":"wait","timeoutMs":5,"clientRequestId":"repeat","target":{"providerInstanceId":"local-codex","model":"test-model"}}}}
            """;
        var response = await ExchangeAsync(dispatch);
        using var payload = ToolPayload(response);
        Assert.True(payload.RootElement.GetProperty("waitTimedOut").GetBoolean());
        var id = payload.RootElement.GetProperty("taskId").GetString()!;
        var execution = await entered.Task.WaitAsync(deadline.Token);
        Assert.Equal(_tempDir, execution.Directory);
        Assert.Equal(selection, execution.Task.Selection);
        Assert.True(coordinator.GetTask(id)!.IsActive);
        Assert.Contains(id, await ExchangeAsync(dispatch));
        Assert.Single(coordinator.ListByParent(parent.ThreadId));

        var another = engine.CreateThread("project", "Project", "Unrelated", selection);
        var unrelatedMcp = CreateServer(engine, another, selection, coordinator);
        var query = $$$$"""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"task_status","arguments":{"taskId":"{{{{id}}}}"}}}""";
        Assert.Contains("outside", await unrelatedMcp.HandleJsonRpcLineAsync(
            $$$$"""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"lc_thread_read","arguments":{"threadId":"{{{{parent.ThreadId}}}}"}}}""", deadline.Token));
        Assert.Contains("isError", await unrelatedMcp.HandleJsonRpcLineAsync(query, deadline.Token));
        var cancelled = await ExchangeAsync(query.Replace("task_status", "task_cancel"));
        Assert.Contains("Cancelled", cancelled);
        Assert.Equal(DelegatedTaskState.Cancelled, coordinator.GetTask(id)!.State);
    }

    [Fact]
    public async Task WaitReturnsAtApprovalAndPublishesFinalResult()
    {
        var (engine, parent, selection) = CreateParent();
        var requestApproval = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var approval = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var coordinator = new DelegationCoordinator(engine, async (_, ct) =>
        {
            await requestApproval.Task.WaitAsync(ct);
            await approval.Task.WaitAsync(ct);
            return new(DelegatedTaskState.Completed, "verified");
        });
        var task = coordinator.Start(new(parent, "run", _tempDir, selection, "Work", "Child", DelegationIsolation.Shared,
            parent.RuntimeMode, parent.InteractionMode));
        var wait = coordinator.WaitAsync(task.TaskId, TimeSpan.FromSeconds(5), deadline.Token);
        coordinator.ReportRunState(task.ChildThreadId!, DelegatedTaskState.Waiting, "approval-1");
        requestApproval.SetResult();
        var result = await wait;
        Assert.False(result.TimedOut);
        Assert.Equal("approval-1", result.Task.PendingApprovalId);
        coordinator.ReportRunState(task.ChildThreadId!, DelegatedTaskState.Running);
        approval.SetResult();
        result = await coordinator.WaitAsync(task.TaskId, TimeSpan.FromSeconds(5), deadline.Token);
        Assert.Equal(DelegatedTaskState.Completed, result.Task.State);
        Assert.Equal("verified", result.Task.Summary);
        Assert.Null(result.Task.PendingApprovalId);
    }

    private static (InMemoryOrchestrationEngine Engine, ThreadRecord Parent, ModelSelection Selection) CreateParent()
    {
        var engine = new InMemoryOrchestrationEngine();
        var selection = new ModelSelection("local-codex", ProviderDriverKind.Codex, "test-model", "high");
        var parent = engine.CreateThread("project", "Project", "Parent", selection, RuntimeMode.Auto);
        return (engine, parent, selection);
    }

    private OrchestratorMcpServer CreateServer(InMemoryOrchestrationEngine engine, ThreadRecord parent,
        ModelSelection selection, DelegationCoordinator coordinator)
    {
        var template = BuiltInProviderCatalog.GetDefaultInstances().First(item => item.Driver == selection.Driver);
        return new(engine, coordinator, () => [template with { InstanceId = selection.InstanceId }],
            new(parent, "run", _tempDir));
    }

    private static JsonDocument ToolPayload(string response)
    {
        using var doc = JsonDocument.Parse(response);
        return JsonDocument.Parse(doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!);
    }

    [Fact]
    public void SessionHandoffResumesByInstanceAndKeepsThePickerSelectionAcrossRestart()
    {
        var path = Path.Combine(_tempDir, "switch.db");
        var modelA = new ModelSelection("codex-a", ProviderDriverKind.Codex, "first-model", "low");
        var modelB = modelA with { ModelId = "second-model" };
        var other = new ModelSelection("claude-a", ProviderDriverKind.Claude, "other-model", "");
        string id;
        using (var engine = new SqliteOrchestrationEngine(path))
        {
            id = engine.CreateThread("project", "Project", "Switch", modelA).ThreadId;
            engine.SwitchModel(id, other); // A picker change while the first request is still running.
            engine.AppendTurn(id, "original question", "original reply", modelA,
                execution: new(modelA, null, null, "codex-scope", "native-codex-id"));
            Assert.Equal(other, engine.GetThread(id)!.Selection);

            var history = engine.GetThread(id)!.Turns;
            var sameInstance = ProviderHandoffPlanner.Plan(history, "codex-scope",
                ProviderHandoffPlanner.FindCheckpoint(history, "codex-scope"));
            Assert.Equal("native-codex-id", sameInstance.NativeSessionId);
            Assert.Null(sameInstance.Context);
            var differentInstance = ProviderHandoffPlanner.Plan(history, "claude-scope", null);
            Assert.Equal("full_thread_summary", differentInstance.Strategy);
            Assert.Contains("original question", differentInstance.Context);

            engine.AppendTurn(id, "new question", "new reply", other,
                execution: new(other, modelA, differentInstance.Strategy, "claude-scope", "native-claude-id"));
            engine.SwitchModel(id, modelB);
        }

        using (var engine = new SqliteOrchestrationEngine(path))
        {
            var history = engine.GetThread(id)!.Turns;
            var checkpoint = ProviderHandoffPlanner.FindCheckpoint(history, "codex-scope");
            var handoff = ProviderHandoffPlanner.Plan(history, "codex-scope", checkpoint);
            Assert.Equal("native-codex-id", handoff.NativeSessionId);
            Assert.Equal("delta_since_target_last_seen", handoff.Strategy);
            Assert.Contains("new question", handoff.Context);
            Assert.DoesNotContain("original question", handoff.Context);
            engine.AppendTurn(id, "interrupted request", "partial reply", modelB,
                execution: new(modelB, other, handoff.Strategy, "codex-scope", Status: ThreadStatus.Interrupted));
            Assert.Null(ProviderHandoffPlanner.FindCheckpoint(engine.GetThread(id)!.Turns, "codex-scope"));
            Assert.Equal(ThreadStatus.Interrupted, engine.GetThread(id)!.Status);
        }
    }

    [Fact]
    public async Task RunningDelegationIsRecoveredAsInterruptedAfterHostRestart()
    {
        var path = Path.Combine(_tempDir, "delegation.db");
        var (_, parentTemplate, selection) = CreateParent();
        var hold = new TaskCompletionSource<DelegationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        string id;
        using (var engine = new SqliteOrchestrationEngine(path))
        {
            var parent = engine.CreateThread(parentTemplate.ProjectId, parentTemplate.ProjectName, "Parent", selection);
            using var coordinator = new DelegationCoordinator(engine, (_, _) => hold.Task);
            var running = coordinator.Start(new(parent, "run", _tempDir, selection, "Work", "Child",
                DelegationIsolation.Shared, parent.RuntimeMode, parent.InteractionMode));
            id = running.TaskId;
            Assert.NotNull(engine.GetThread(running.ChildThreadId!));
        }

        using (var engine = new SqliteOrchestrationEngine(path))
        using (var recovered = new DelegationCoordinator(engine, (_, _) => throw new InvalidOperationException("Should not restart automatically")))
        {
            var task = recovered.GetTask(id)!;
            Assert.Equal(DelegatedTaskState.Interrupted, task.State);
            Assert.Equal(ThreadStatus.Interrupted, engine.GetThread(task.ChildThreadId!)!.Status);
            Assert.Contains(task.ParentThreadId, recovered.ParentsWithPendingResults());
        }
    }

    [Fact]
    public async Task CodexDriverResumesTheRecordedSessionAndProjectsNativeAgentEvents()
    {
        if (OperatingSystem.IsWindows()) return;
        var executable = Path.Combine(_tempDir, "codex-test");
        var capturedArgs = Path.Combine(_tempDir, "arguments");
        var frames = Path.Combine(_tempDir, "frames");
        await ExecutableFixture.WriteAsync(executable, """
            #!/bin/sh
            printf '%s\n' "$@" > "$LIBERCODE_TEST_ARGUMENTS"
            capture() { IFS= read -r line || exit 4; printf '%s\n' "$line" >> "$LIBERCODE_TEST_FRAMES"; }
            capture
            printf '%s\n' '{"id":1,"result":{}}'
            capture
            capture
            printf '%s\n' '{"id":2,"result":{"thread":{"id":"test-native-session"}}}'
            capture
            printf '%s\n' '{"id":3,"result":{"turn":{"id":"turn-1"}}}'
            printf '%s\n' '{"method":"item/started","params":{"threadId":"test-native-session","turnId":"turn-1","item":{"type":"collabAgentToolCall","tool":"spawnAgent","receiverThreadIds":["agent-1"],"prompt":"Read project metadata"}}}'
            printf '%s\n' '{"method":"item/completed","params":{"threadId":"test-native-session","turnId":"turn-1","item":{"type":"collabAgentToolCall","agentsStates":{"agent-1":{"status":"completed","message":"Metadata read"}}}}}'
            printf '%s\n' '{"id":"bad-turn","method":"item/commandExecution/requestApproval","params":{"threadId":"test-native-session","turnId":"other-turn","itemId":"shell-1","command":"printf ready"}}'
            capture
            printf '%s\n' '{"id":"shell-approval","method":"item/commandExecution/requestApproval","params":{"threadId":"test-native-session","turnId":"turn-1","itemId":"shell-1","command":"printf ready"}}'
            capture
            printf '%s\n' '{"method":"item/completed","params":{"threadId":"test-native-session","turnId":"turn-1","item":{"id":"assistant-1","type":"agentMessage","text":"Done"}}}'
            printf '%s\n' '{"method":"turn/completed","params":{"threadId":"test-native-session","turn":{"id":"turn-1","status":"completed"}}}'
            """ + "\n");
        var launch = new ProviderLaunch(executable, [], new Dictionary<string, string>
        {
            ["LIBERCODE_TEST_ARGUMENTS"] = capturedArgs, ["LIBERCODE_TEST_FRAMES"] = frames
        });
        var selection = new ModelSelection("codex", ProviderDriverKind.Codex, "switched-model", "high");
        var request = new ProviderTurnRequest(_tempDir, "Continue", selection, RuntimeMode.ApprovalRequired, InteractionMode.Default, launch,
            ResumeSessionId: "test-native-session", Orchestrator: new("/path/to/bridge", ["--mcp-bridge", "test-pipe"]));

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var events = new List<ProviderStreamEvent>();
        await foreach (var item in new CodexCliDriver().ExecuteTurnAsync(request, deadline.Token))
        {
            events.Add(item);
            if (item.Kind == ProviderStreamEventKind.ApprovalRequired)
                Assert.True(item.Approval!.TryDecide(ProviderApprovalDecision.AllowOnce));
        }
        Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.SessionIdentity && evt.Text == "test-native-session");
        Assert.Contains(events, evt => evt.Subagent is { Id: "agent-1", Status: ThreadStatus.Completed, Detail: "Metadata read" });
        Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.Completed);
        Assert.Contains("printf ready", Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.ApprovalRequired).Approval!.Action);
        var arguments = await File.ReadAllLinesAsync(capturedArgs);
        Assert.Contains("mcp_servers.libercode.command=\"/path/to/bridge\"", arguments);
        Assert.Equal("app-server", arguments[^1]);
        var protocol = await File.ReadAllLinesAsync(frames);
        Assert.Contains("\"method\":\"thread/resume\"", protocol[2]);
        Assert.Contains("\"threadId\":\"test-native-session\"", protocol[2]);
        Assert.Contains("\"effort\":\"high\"", protocol[3]);
        Assert.Contains("\"type\":\"readOnly\"", protocol[3]);
        Assert.Contains("\"decision\":\"cancel\"", protocol[4]);
        Assert.Contains("\"id\":\"shell-approval\"", protocol[5]);
        Assert.Contains("\"decision\":\"accept\"", protocol[5]);
    }

    [Fact]
    public async Task WorktreeManager_CreatesListsAndRemovesIsolatedWorktree()
    {
        var repoDir = Path.Combine(_tempDir, "repo");
        var wtRoot = Path.Combine(_tempDir, "worktrees");
        Directory.CreateDirectory(repoDir);

        await RunGitAsync(repoDir, "init");
        await RunGitAsync(repoDir, "config user.email test@libercode.dev");
        await RunGitAsync(repoDir, "config user.name LiberCode");
        await File.WriteAllTextAsync(Path.Combine(repoDir, "README.md"), "# Test");
        await RunGitAsync(repoDir, "add .");
        await RunGitAsync(repoDir, "commit -m init");

        var manager = new WorktreeManager();
        var created = await manager.CreateWorktreeAsync(repoDir, "agent-branch", worktreesRoot: wtRoot);
        Assert.True(created.Success, created.ErrorMessage);
        Assert.True(Directory.Exists(created.WorktreePath));

        var list = await manager.ListAsync(repoDir);
        Assert.True(list.Count >= 2);

        var removed = await manager.RemoveWorktreeAsync(repoDir, created.WorktreePath, force: true);
        Assert.True(removed);
    }

    private static async Task RunGitAsync(string cwd, string args)
    {
        var psi = new ProcessStartInfo("git", args)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi)!;
        await p.WaitForExitAsync();
        Assert.Equal(0, p.ExitCode);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
