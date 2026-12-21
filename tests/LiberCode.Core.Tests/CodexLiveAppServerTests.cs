using System.Diagnostics;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Mcp;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexLiveAppServerTests
{
    [Fact]
    public async Task AuthorizedNativeResumeReusesPidButReloadsOnlyItsNewBridge()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        var first = await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-one"));
        var second = await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-two", resume: "native-fixture"));

        Assert.Equal("starting", Assert.Single(first, evt => evt.Kind == ProviderStreamEventKind.StartupPhase).Text);
        Assert.Equal(ProviderStreamEventKind.StartupPhase, second[0].Kind);
        Assert.Equal("resume", Assert.Single(second, evt => evt.Kind == ProviderStreamEventKind.StartupPhase).Text);
        Assert.All(new[] { first, second }, events =>
        {
            Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
            Assert.Equal("current reply", Assert.Single(events, item => item.Kind == ProviderStreamEventKind.TextDelta).Text);
        });
        var pid = int.Parse(Assert.Single(fixture.Pids()));
        Assert.Equal("turn-1", Assert.Single(first, item => item.Kind == ProviderStreamEventKind.SessionIdentity).NativeTurnId);
        var receipt = Assert.Single(second, item => item.Kind == ProviderStreamEventKind.SessionIdentity);
        Assert.Equal("turn-2", receipt.NativeTurnId);
        Assert.True(ProviderPromptDelivery.IsConfirmed(ProviderDriverKind.Codex, "native-fixture", receipt));
        Assert.False(ProviderPromptDelivery.IsConfirmed(ProviderDriverKind.Codex, "native-fixture", receipt with { NativeTurnId = null }));
        Assert.False(ProviderPromptDelivery.IsConfirmed(ProviderDriverKind.Codex, "native-fixture", receipt with { Kind = ProviderStreamEventKind.TextDelta }));
        Assert.False(ProviderPromptDelivery.IsConfirmed(ProviderDriverKind.Codex, "foreign-native", receipt));
        Assert.Equal(["app-server"], fixture.Arguments());
        var startup = fixture.Frames().Where(frame => Method(frame) is "thread/start" or "thread/resume").ToArray();
        Assert.Equal(["thread/start", "thread/resume"], startup.Select(Method));
        Assert.Equal(["pipe-one"], BridgeArgs(startup[0]));
        Assert.Equal(["pipe-two"], BridgeArgs(startup[1]));
        Assert.Equal("native-fixture", startup[1].GetProperty("params").GetProperty("threadId").GetString());
        Assert.True(startup[1].GetProperty("params").GetProperty("excludeTurns").GetBoolean());
        Assert.Single(fixture.Frames(), frame => Method(frame) == "initialize");
        Assert.Equal(2, fixture.Frames().Count(frame => Method(frame) == "thread/unsubscribe"));

        driver.Dispose();
        await AssertReapedAsync(pid);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-three", resume: "native-fixture")));
    }

    [Fact]
    public async Task DesktopBridgeKeepsNativeThreadLoadedAcrossTurnsAndDifferentConversations()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver(TimeSpan.FromSeconds(10),
            createRetainedBridge: server => new RetainedOrchestratorPipe(server, listen: false));
        var engine = new InMemoryOrchestrationEngine();
        using var tasks = new DelegationCoordinator(engine, (_, _) => Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, null)));
        var first = fixture.Request("owner-a", "old-turn");
        var second = fixture.Request("owner-b", "other-turn");
        var a = engine.CreateThread("project", "Project", "A", first.Selection);
        var b = engine.CreateThread("project", "Project", "B", second.Selection);
        ProviderTurnRequest Desktop(ProviderTurnRequest request, ThreadRecord thread, string runId) => request with
        {
            Orchestrator = new("/fixture/libercode", ["--mcp-bridge", "do-not-export-" + runId]),
            CodexOrchestrator = new(engine, tasks, () => [], new(thread, runId, fixture.Root))
        };

        Assert.Equal(ProviderStreamEventKind.Completed, (await fixture.RunAsync(driver, Desktop(first, a, "one")))[^1].Kind);
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "native-id"), "native-b");
        Assert.Equal(ProviderStreamEventKind.Completed, (await fixture.RunAsync(driver, Desktop(second, b, "two")))[^1].Kind);
        var again = Desktop(first with { ResumeSessionId = "native-fixture", Prompt = "only new input",
            Selection = first.Selection with { Effort = "high" } }, a, "three");
        var events = await fixture.RunAsync(driver, again);
        Assert.Equal("ready", Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.StartupPhase).Text);
        Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);

        var frames = fixture.Frames();
        Assert.DoesNotContain(frames, frame => Method(frame) is "thread/resume" or "thread/unsubscribe");
        Assert.Equal(2, frames.Count(frame => Method(frame) == "thread/start"));
        var latest = frames.Last(frame => Method(frame) == "turn/start").GetProperty("params");
        Assert.Equal("native-fixture", latest.GetProperty("threadId").GetString());
        Assert.Equal("high", latest.GetProperty("effort").GetString());
        Assert.Equal("only new input", Assert.Single(latest.GetProperty("input").EnumerateArray()).GetProperty("text").GetString());
        Assert.All(frames.Where(f => Method(f) == "thread/start"), f =>
        {
            Assert.Equal("--mcp-bridge", BridgeArgs(f)[0]);
            Assert.StartsWith("lc-agent-", BridgeArgs(f)[1]);
        });
        Assert.Equal(2, fixture.Pids().Distinct().Count());
    }

    [Fact]
    public async Task DesktopBridgeRequiresNativeToolAnnouncementFromTheCurrentThreadAndTurn()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "mcp-tool"), "");
        var createBridge = new TaskCompletionSource<RetainedOrchestratorPipe>(TaskCreationOptions.RunContinuationsAsynchronously);
        var nativeWrongTurnProcessed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var driver = new CodexCliDriver(TimeSpan.FromSeconds(10), createRetainedBridge: server =>
        {
            var bridge = new RetainedOrchestratorPipe(server, listen: false);
            createBridge.SetResult(bridge);
            return bridge;
        });
        var request = fixture.Request("owner-a", "unused");
        var engine = new InMemoryOrchestrationEngine();
        using var tasks = new DelegationCoordinator(engine, (_, _) => Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, null)));
        var thread = engine.CreateThread("project", "Project", "A", request.Selection);
        request = request with
        {
            Orchestrator = new("/fixture/libercode", ["--mcp-bridge", "one-shot"]),
            CodexOrchestrator = new(engine, tasks, () => [], new(thread, "one", fixture.Root))
        };

        async Task<bool> StreamAsync()
        {
            var completed = false;
            await foreach (var evt in driver.ExecuteTurnAsync(request, deadline.Token))
            {
                if (evt.Kind == ProviderStreamEventKind.TextDelta) nativeWrongTurnProcessed.TrySetResult();
                if (evt.Kind == ProviderStreamEventKind.Completed) completed = true;
            }
            return completed;
        }

        var streaming = StreamAsync();
        var gate = await createBridge.Task.WaitAsync(deadline.Token);
        await nativeWrongTurnProcessed.Task.WaitAsync(deadline.Token);
        const string rpc = """
            {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"orchestrator_capabilities","arguments":{}}}
            """;
        var attempt = gate.HandleAsync(rpc, deadline.Token);
        Assert.False(attempt.IsCompleted);
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "allow-tool"), "", deadline.Token);
        Assert.Contains("providers", await attempt.WaitAsync(deadline.Token));
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "tool-received"), "", deadline.Token);
        Assert.True(await streaming.WaitAsync(deadline.Token));
        Assert.Contains("No authorized", await gate.HandleAsync(rpc, deadline.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DesktopBridgeResumesSameIdentityAfterFailedTurnOrPolicyChange(bool changePolicy)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver(TimeSpan.FromSeconds(10),
            createRetainedBridge: server => new RetainedOrchestratorPipe(server, listen: false));
        var engine = new InMemoryOrchestrationEngine();
        using var tasks = new DelegationCoordinator(engine, (_, _) => Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, null)));
        var request = fixture.Request("owner-a", "unused");
        var thread = engine.CreateThread("project", "Project", "A", request.Selection);
        ProviderTurnRequest Turn(string run, string? session, RuntimeMode mode) => request with
        {
            RuntimeMode = mode, ResumeSessionId = session,
            Orchestrator = new("/fixture/libercode", ["--mcp-bridge", "one-shot"]),
            CodexOrchestrator = new(engine, tasks, () => [], new(thread with { RuntimeMode = mode }, run, fixture.Root))
        };
        if (!changePolicy) await File.WriteAllTextAsync(Path.Combine(fixture.Root, "fail-turn"), "503");
        var first = await fixture.RunAsync(driver, Turn("one", null, RuntimeMode.ApprovalRequired));
        Assert.Equal(changePolicy ? ProviderStreamEventKind.Completed : ProviderStreamEventKind.Error, first[^1].Kind);
        File.Delete(Path.Combine(fixture.Root, "fail-turn"));
        var next = await fixture.RunAsync(driver, Turn("two", "native-fixture", changePolicy ? RuntimeMode.Auto : RuntimeMode.ApprovalRequired));
        Assert.Equal(ProviderStreamEventKind.Completed, next[^1].Kind);
        var frames = fixture.Frames();
        Assert.Single(frames, f => Method(f) == "thread/start");
        var resumed = Assert.Single(frames, f => Method(f) == "thread/resume");
        Assert.Equal("native-fixture", resumed.GetProperty("params").GetProperty("threadId").GetString());
        Assert.True(resumed.GetProperty("params").GetProperty("excludeTurns").GetBoolean());
        Assert.Equal(2, fixture.Pids().Distinct().Count());
    }

    [Fact]
    public async Task ReopenedFailedTurnContinuesOriginalNativeIdAndNeverReplaysEarlierPrompts()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        var database = Path.Combine(fixture.Root, "workspace.db");
        var request = fixture.Request("owner-a", "pipe-one") with { Prompt = "expensive prior prompt" };
        string appThread;
        using (var engine = new SqliteOrchestrationEngine(database))
        using (var driver = new CodexCliDriver())
        {
            appThread = engine.CreateThread("project", "Fixture", "Conversation", request.Selection).ThreadId;
            var first = await fixture.RunAsync(driver, request);
            var original = Assert.Single(first, e => e.Kind == ProviderStreamEventKind.SessionIdentity).Text;
            engine.AppendTurn(appThread, request.Prompt, "earlier visible output", request.Selection,
                execution: new(request.Selection, null, null, "scope", original));
            await File.WriteAllTextAsync(Path.Combine(fixture.Root, "fail-turn"), "503");
            var failed = await fixture.RunAsync(driver, request with { ResumeSessionId = original, Prompt = "failed prompt" });
            Assert.Equal(ProviderStreamEventKind.Error, failed[^1].Kind);
            var retained = ProviderHandoffPlanner.RetainExactSession(
                Assert.Single(failed, e => e.Kind == ProviderStreamEventKind.SessionIdentity).Text, original, true, ThreadStatus.Failed);
            engine.AppendTurn(appThread, "failed prompt", "partial previous text", request.Selection,
                execution: new(request.Selection, request.Selection, null, "scope", retained,
                    Status: ThreadStatus.Failed, NativeSessionConfirmed: retained is not null));
        }
        File.Delete(Path.Combine(fixture.Root, "fail-turn"));
        using var reopened = new SqliteOrchestrationEngine(database);
        using var restarted = new CodexCliDriver();
        var history = reopened.GetThread(appThread)!.Turns;
        var plan = ProviderHandoffPlanner.Plan(history, "scope", ProviderHandoffPlanner.FindCheckpoint(history, "scope"));
        Assert.Equal("native-fixture", plan.NativeSessionId);
        Assert.Null(plan.Context);
        var next = await fixture.RunAsync(restarted, request with
        {
            ResumeSessionId = plan.NativeSessionId, Prompt = "latest question only", RequireExactResume = true
        });
        Assert.Equal(ProviderStreamEventKind.Completed, next[^1].Kind);
        var frames = fixture.Frames();
        Assert.Single(frames, e => Method(e) == "thread/start");
        var resumes = frames.Where(e => Method(e) == "thread/resume").ToArray();
        Assert.Equal(2, resumes.Length);
        Assert.All(resumes, e => Assert.Equal("native-fixture", e.GetProperty("params").GetProperty("threadId").GetString()));
        var turn = frames.Last(e => Method(e) == "turn/start").GetProperty("params");
        Assert.Equal("latest question only", Assert.Single(turn.GetProperty("input").EnumerateArray()).GetProperty("text").GetString());
        Assert.Equal(2, fixture.Pids().Distinct().Count());
    }

    [Fact]
    public async Task UnexpectedCodexEventStreamCloseReleasesProcessAndShowsSafeRetryGuidance()
    {
        if (OperatingSystem.IsWindows()) return;
        using var legacy = await Fixture.CreateAsync();
        using var legacyDriver = new CodexCliDriver();
        await File.WriteAllTextAsync(Path.Combine(legacy.Root, "close-event-stream"), "exit");
        var failed = await legacy.RunAsync(legacyDriver, legacy.Request("owner-legacy", "pipe-one") with
        {
            CodexThreadReuseScope = null
        });
        var error = Assert.Single(failed, item => item.Kind == ProviderStreamEventKind.Error);
        Assert.Contains("重试", error.Text);
        Assert.DoesNotContain("PRIVATE-FIXTURE", error.Text);
        Assert.DoesNotContain(failed, item => item.Kind == ProviderStreamEventKind.Completed);

        using var scoped = await Fixture.CreateAsync();
        using var scopedDriver = new CodexCliDriver();
        var control = Path.Combine(scoped.Root, "close-event-stream");
        await File.WriteAllTextAsync(control, "stay-alive");
        var request = scoped.Request("owner-scoped", "pipe-one");
        var interrupted = await scoped.RunAsync(scopedDriver, request);
        Assert.Equal(ProviderStreamEventKind.Error, interrupted[^1].Kind);
        Assert.Contains("重试", interrupted[^1].Text);
        var session = Assert.Single(interrupted, item => item.Kind == ProviderStreamEventKind.SessionIdentity).Text;
        Assert.Equal("native-fixture", session);
        File.Delete(control);
        var retried = await scoped.RunAsync(scopedDriver, request with
        {
            ResumeSessionId = session, RequireExactResume = true, Prompt = "explicit retry only"
        });
        Assert.Equal(ProviderStreamEventKind.Completed, retried[^1].Kind);
        Assert.Equal(2, scoped.Pids().Distinct().Count());
        Assert.Single(scoped.Frames(), frame => Method(frame) == "thread/start");
        var resumed = Assert.Single(scoped.Frames(), frame => Method(frame) == "thread/resume");
        Assert.Equal(session, resumed.GetProperty("params").GetProperty("threadId").GetString());
    }

    [Fact]
    public async Task UsagePersistsExactTurnCountersAndNeverImportsResumeReplay()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        var shape = Path.Combine(fixture.Root, "usage");
        await File.WriteAllTextAsync(shape, "initial");
        var database = Path.Combine(fixture.Root, "workspace.db");
        var request = fixture.Request("owner-a", "pipe-one");
        string appThread;
        using (var engine = new SqliteOrchestrationEngine(database))
        using (var driver = new CodexCliDriver())
        {
            appThread = engine.CreateThread("project", "Fixture", "Conversation", request.Selection).ThreadId;
            var first = await fixture.RunAsync(driver, request);
            var usage = Assert.IsType<CodexTurnUsage>(first[^1].CodexUsage);
            Assert.Equal(new CodexTokenCounts(25, 12, 5, 0, null), usage.ObservedTurn);
            Assert.Equal(new CodexTokenCounts(15, 12, 3, 0, null), usage.LastResponse);
            Assert.Equal(new CodexTokenCounts(125, 52, 25, 4, null), usage.ThreadTotal);
            Assert.Equal(258400L, usage.ModelContextWindow);
            Assert.True(usage.TurnCompleted);
            engine.AppendTurn(appThread, "synthetic turn", "reply", request.Selection,
                execution: new(request.Selection, null, null, "scope", "native-fixture", CodexUsage: usage));
        }
        using var reopened = new SqliteOrchestrationEngine(database);
        Assert.Equal(12L, Assert.Single(reopened.GetThread(appThread)!.Turns).Execution?.CodexUsage?.ObservedTurn.CachedInput);
        using var restarted = new CodexCliDriver();
        await File.WriteAllTextAsync(shape, "replay-only");
        var resumed = request with { ResumeSessionId = "native-fixture", RequireExactResume = true };
        var noReport = await fixture.RunAsync(restarted, resumed);
        Assert.Equal(ProviderStreamEventKind.Completed, noReport[^1].Kind);
        Assert.All(noReport, item => Assert.Null(item.CodexUsage));

        await File.WriteAllTextAsync(shape, "zero");
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "fail-turn"), "503");
        var failed = await fixture.RunAsync(restarted, resumed);
        Assert.Equal(ProviderStreamEventKind.Error, failed[^1].Kind);
        var partial = Assert.IsType<CodexTurnUsage>(failed[^1].CodexUsage);
        Assert.Equal(10L, partial.ObservedTurn.Input);
        Assert.Equal(0L, partial.ObservedTurn.CachedInput);
        Assert.Null(partial.ObservedTurn.CacheWriteInput);
        Assert.False(partial.TurnCompleted);
        Assert.Equal(2, fixture.Pids().Distinct().Count());
    }

    // T3 15a3ce8 apps/server/src/provider/TurnTokenUsage.test.ts:28-63.
    [Theory]
    [InlineData("t3-resumed", false, 30L, 15L, 8L)]
    [InlineData("t3-compaction-reset", true, 120L, 45L, 23L)]
    public async Task T3CodexUsageAccountsForDuplicateFramesAndCompactionResets(string mode, bool failed,
        long input, long cached, long output)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "usage"), mode);
        if (failed) await File.WriteAllTextAsync(Path.Combine(fixture.Root, "fail-turn"), "503");
        var request = fixture.Request("owner-a", "pipe-one", resume: "native-fixture") with { RequireExactResume = true };
        var events = await fixture.RunAsync(driver, request);
        Assert.Equal(failed ? ProviderStreamEventKind.Error : ProviderStreamEventKind.Completed, events[^1].Kind);
        var measured = Assert.IsType<CodexTurnUsage>(events[^1].CodexUsage);
        Assert.Equal(new CodexTokenCounts(input, cached, output, 0), measured.ObservedTurn);
        Assert.Equal(!failed, measured.TurnCompleted);
        Assert.Equal(failed, measured.HasSubagents);
        Assert.DoesNotContain(fixture.Frames(), frame => Method(frame) == "thread/start");
        Assert.Single(fixture.Frames(), frame => Method(frame) == "thread/resume");
    }

    [Theory]
    [InlineData("/goal", "thread/goal/get", false)]
    [InlineData("/goal pause", "thread/goal/set", false)]
    [InlineData("/goal clear", "thread/goal/clear", false)]
    [InlineData("/goal resume", "thread/goal/set", true)]
    [InlineData("/goal Finish the report", "thread/goal/set", true)]
    public async Task CodexGoalUsesDedicatedNativeRequests(string prompt, string method, bool startsTurn)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        var request = fixture.Request("owner-a", "pipe-a", "native-fixture") with
        {
            Prompt = prompt, CodexGoal = CodexGoalCommand.Parse(prompt)
        };
        var events = await fixture.RunAsync(driver, request);
        Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
        var frames = fixture.Frames();
        Assert.Contains(frames, frame => Method(frame) == method &&
            frame.GetProperty("params").GetProperty("threadId").GetString() == "native-fixture");
        Assert.Equal(startsTurn, frames.Any(frame => Method(frame) == "turn/start"));
        if (startsTurn)
        {
            Assert.Equal(2, events.Count(item => item.Kind == ProviderStreamEventKind.SessionIdentity));
            Assert.DoesNotContain(frames, frame => Method(frame) == "turn/start" && frame.ToString().Contains("/goal"));
        }
    }

    [Theory]
    [InlineData(" /compact ", false, true)]
    [InlineData("/compact", true, false)]
    [InlineData("Continue the work", false, false)]
    public async Task CodexUsesNativeCompactionOnlyForTheAttachmentFreeExactCommand(
        string prompt, bool attachment, bool native)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        var path = Path.Combine(fixture.Root, "notes.txt");
        await File.WriteAllTextAsync(path, "synthetic attachment\n");
        var request = fixture.Request("owner-a", "pipe-a", resume: "native-fixture") with
        {
            Prompt = prompt,
            RequireExactResume = true,
            Attachments = attachment ? [new("notes.txt", "text/plain", path)] : []
        };
        if (!native) await File.WriteAllTextAsync(Path.Combine(fixture.Root, "ordinary-compaction-items"), "");
        var previousFrames = 0;
        if (native)
        {
            var warm = await fixture.RunAsync(driver, request with { Prompt = "warm the same fixture session" });
            Assert.Equal(ProviderStreamEventKind.Completed, warm[^1].Kind);
            Assert.Single(fixture.Pids());
            previousFrames = fixture.Frames().Length;
        }
        var events = await fixture.RunAsync(driver, request);
        Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
        var wire = fixture.Frames().Skip(previousFrames);
        var actions = wire.Where(f => Method(f) is "thread/compact/start" or "turn/start").ToArray();
        Assert.True(actions.Length == 1 && Method(actions[0]) == (native ? "thread/compact/start" : "turn/start"),
            "An exact attachment-free compact request uses the native command rather than a prompt.");
        var parameters = actions[0].GetProperty("params");
        Assert.Equal("native-fixture", parameters.GetProperty("threadId").GetString());
        if (native)
        {
            Assert.False(parameters.TryGetProperty("input", out _));
            Assert.Equal(2, fixture.Pids().Distinct().Count());
            Assert.Equal("compact-fixture", Assert.Single(events, e => e.Kind == ProviderStreamEventKind.SessionIdentity).NativeTurnId);
            var compact = events.Where(e => e.ToolName == "context_compaction").ToArray();
            Assert.True(compact.Length == 2,
                "The scoped native compaction projects exactly one running and one completed update.");
            Assert.Equal(new[] { ProviderStreamEventKind.ToolCallStarted, ProviderStreamEventKind.ToolCallCompleted },
                compact.Select(e => e.Kind));
            Assert.All(compact, e =>
            {
                Assert.Equal("codex-compaction:compact-item", e.ActivityId);
                Assert.Equal("压缩上下文", e.ToolDisplayName);
                Assert.True(e.IsOwnedExplicitCodexCompaction);
                Assert.Equal("compact-fixture", e.NativeTurnId);
                Assert.False(e.ToolFailed);
            });
            Assert.DoesNotContain(events, e => e.Kind == ProviderStreamEventKind.Error);

        }
        else
        {
            if (attachment)
                Assert.Contains("notes.txt", parameters.GetProperty("input").GetRawText(), StringComparison.Ordinal);
            var compact = events.Where(e => e.ToolName == "context_compaction").ToArray();
            Assert.Equal(new[] { ProviderStreamEventKind.ToolCallStarted, ProviderStreamEventKind.ToolCallCompleted },
                compact.Select(e => e.Kind));
            Assert.All(compact, e =>
            {
                Assert.Equal("codex-compaction:ordinary-compact", e.ActivityId);
                Assert.False(e.IsOwnedExplicitCodexCompaction);
                Assert.Null(e.NativeTurnId);
            });
        }
    }

    [Theory]
    [InlineData("stopped", true, false)]
    [InlineData("completed-turn", true, true)]
    [InlineData("wrong-thread", false, false)]
    [InlineData("wrong-turn", false, false)]
    [InlineData("unscoped", false, false)]
    [InlineData("warning", false, false)]
    [InlineData("failed", false, false)]
    public async Task ScopedStoppedCodexHookExplainsOnlyTheOwningTurn(string mode, bool expected, bool completed)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        var marker = Path.Combine(fixture.Root, "hook-mode");
        await File.WriteAllTextAsync(marker, mode);
        var request = fixture.Request("owner-a", "pipe-a", resume: "native-fixture") with { RequireExactResume = true };
        var events = await fixture.RunAsync(driver, request);
        var activity = events.Where(item => item.ToolName == "codex_hook_stop").ToArray();
        Assert.True(activity.Length == (expected ? 1 : 0),
            "Only a matching stopped Codex hook explains its owning turn.");
        if (expected)
            Assert.Contains("Save a checkpoint before compacting.", activity[0].Text);
        Assert.DoesNotContain(events, item => item.Text.Contains("unrelated diagnostic", StringComparison.Ordinal));
        Assert.Equal(completed ? ProviderStreamEventKind.Completed : ProviderStreamEventKind.Error, events[^1].Kind);
        if (expected && !completed)
            Assert.Contains("Save a checkpoint before compacting.", events[^1].Text);

        File.Delete(marker);
        var next = await fixture.RunAsync(driver, request with { Prompt = "new turn after the fixture" });
        Assert.Equal(ProviderStreamEventKind.Completed, next[^1].Kind);
        Assert.DoesNotContain(next, item => item.ToolName == "codex_hook_stop");
    }

    [Fact]
    public async Task IdleExpiryReleasesTheServerWithoutForgettingTheNativeConversation()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver(TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(120));
        var request = fixture.Request("owner-a", "pipe-one");
        var first = await fixture.RunAsync(driver, request);
        var native = Assert.Single(first, e => e.Kind == ProviderStreamEventKind.SessionIdentity).Text;
        await AssertReapedAsync(int.Parse(Assert.Single(fixture.Pids())));
        var next = await fixture.RunAsync(driver, request with { ResumeSessionId = native, Prompt = "next" });
        Assert.Equal(ProviderStreamEventKind.Completed, next[^1].Kind);
        Assert.Equal(2, fixture.Pids().Distinct().Count());
        Assert.Single(fixture.Frames(), e => Method(e) == "thread/start");
        Assert.Single(fixture.Frames(), e => Method(e) == "thread/resume");
    }

    [Theory]
    [InlineData("owner-a", "another-native", RuntimeMode.ApprovalRequired)]
    [InlineData("owner-a", "native-fixture", RuntimeMode.FullAccess)]
    public async Task DifferentNativeIdentityOrPolicyNeverRentsOtherwiseMatchingProcess(string owner, string nativeId, RuntimeMode policy)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        Assert.Contains(await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-one")),
            item => item.Kind == ProviderStreamEventKind.Completed);
        if (nativeId != "native-fixture")
            await File.WriteAllTextAsync(Path.Combine(fixture.Root, "native-id"), nativeId);
        Assert.Contains(await fixture.RunAsync(driver, fixture.Request(owner, "pipe-two", nativeId, policy)),
            item => item.Kind == ProviderStreamEventKind.Completed);

        Assert.Equal(2, fixture.Pids().Distinct().Count());
        await AssertReapedAsync(int.Parse(fixture.Pids()[0]));
        Assert.Equal(2, fixture.Frames().Count(frame => Method(frame) == "initialize"));
    }

    [Fact]
    public async Task MatchingOwnerBoundariesReuseOneProcessAcrossExplicitlyUnloadedConversations()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        var first = await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-a"));
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "native-id"), "native-b");
        var second = await fixture.RunAsync(driver, fixture.Request("owner-b", "pipe-b"));
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "native-id"), "native-fixture");
        var returned = await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-a-new", "native-fixture"));

        Assert.All(new[] { first, second, returned }, events => Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind));
        Assert.Equal("ready", Assert.Single(second, evt => evt.Kind == ProviderStreamEventKind.StartupPhase).Text);
        Assert.Equal("resume", Assert.Single(returned, evt => evt.Kind == ProviderStreamEventKind.StartupPhase).Text);
        Assert.Single(fixture.Pids());
        Assert.Equal(["app-server"], fixture.Arguments());
        var loads = fixture.Frames().Where(frame => Method(frame) is "thread/start" or "thread/resume").ToArray();
        Assert.Equal(["thread/start", "thread/start", "thread/resume"], loads.Select(Method));
        Assert.Equal(["pipe-a", "pipe-b", "pipe-a-new"], loads.Select(frame => Assert.Single(BridgeArgs(frame))));
        var order = fixture.Frames().Select(frame => Method(frame) ?? "").ToArray();
        Assert.Equal(["initialize", "initialized", "thread/start", "turn/start", "thread/unsubscribe",
            "thread/start", "turn/start", "thread/unsubscribe", "thread/resume", "turn/start", "thread/unsubscribe"], order);
    }

    [Fact]
    public async Task UnrelatedFailedScopeKeepsExistingWarmCodexProcess()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        var request = fixture.Request("owner-a", "pipe-a");
        var first = await fixture.RunAsync(driver, request);
        Assert.Equal(ProviderStreamEventKind.Completed, first[^1].Kind);
        var native = Assert.Single(first, item => item.Kind == ProviderStreamEventKind.SessionIdentity).Text;
        var originalPid = int.Parse(Assert.Single(fixture.Pids()));

        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "native-id"), "native-b");
        var failTurn = Path.Combine(fixture.Root, "fail-turn");
        await File.WriteAllTextAsync(failTurn, "503");
        var other = fixture.Request("owner-b", "pipe-b") with { CodexThreadReuseScope = "fixture-scope-b" };
        var failed = await fixture.RunAsync(driver, other);
        Assert.Equal(ProviderStreamEventKind.Error, failed[^1].Kind);
        var pids = fixture.Pids();
        Assert.Equal(2, pids.Length);
        Assert.Equal(originalPid, int.Parse(pids[0]));
        await AssertReapedAsync(int.Parse(pids[1]));

        File.Delete(failTurn);
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "native-id"), native);
        var returned = await fixture.RunAsync(driver, request with { ResumeSessionId = native, RequireExactResume = true });
        Assert.Equal(ProviderStreamEventKind.Completed, returned[^1].Kind);
        Assert.True(fixture.Pids().SequenceEqual(pids), "The resumed original turn should not start a third process.");
        var resumed = Assert.Single(fixture.Frames(), frame => Method(frame) == "thread/resume");
        Assert.Equal(native, resumed.GetProperty("params").GetProperty("threadId").GetString());
    }

    [Fact]
    public async Task KnownNativeIdCannotCrossAppOwnerOrAccountEvenAfterItsProcessExits()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "reject-unload"), "fixture");
        using var driver = new CodexCliDriver();
        Assert.Contains(await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-a")),
            item => item.Kind == ProviderStreamEventKind.Completed);
        await AssertReapedAsync(int.Parse(Assert.Single(fixture.Pids())));

        var otherOwner = fixture.Request("owner-b", "pipe-b", "native-fixture");
        var sameOwner = fixture.Request("owner-a", "pipe-a-new", "native-fixture");
        var alternateHome = Directory.CreateDirectory(Path.Combine(fixture.Root, "another account")).FullName;
        var env = new Dictionary<string, string> { ["CODEX_HOME"] = alternateHome };
        var otherAccount = sameOwner with
        {
            Launch = sameOwner.Launch! with { Environment = env },
            Configuration = sameOwner.Configuration! with { HomePath = alternateHome },
            CodexThreadReuseScope = "different-account-scope"
        };

        foreach (var rejected in new[] { otherOwner, otherAccount })
        {
            var error = Assert.Single(await fixture.RunAsync(driver, rejected));
            Assert.Equal(ProviderStreamEventKind.Error, error.Kind);
            Assert.Null(error.CodexUsage);
        }
        Assert.Single(fixture.Pids());
        Assert.Single(fixture.Frames(), frame => Method(frame) == "turn/start");
        Assert.DoesNotContain(fixture.Frames(), frame => Method(frame) == "thread/resume");
    }

    [Fact]
    public async Task AlreadyAbsentStatusDoesNotPermitCrossConversationLease()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "absent-unload"), "fixture");
        using var driver = new CodexCliDriver();
        Assert.Contains(await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-a")),
            item => item.Kind == ProviderStreamEventKind.Completed);
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "native-id"), "native-b");

        Assert.Contains(await fixture.RunAsync(driver, fixture.Request("owner-b", "pipe-b")),
            item => item.Kind == ProviderStreamEventKind.Completed);
        Assert.Equal(2, fixture.Pids().Length);
        await AssertReapedAsync(int.Parse(fixture.Pids()[0]));
    }

    [Theory]
    [InlineData("0.155.0")]
    [InlineData("0.172.0-alpha.2")]
    public async Task UnverifiedVersionFallsBackBeforeAnyThreadOrPromptAndKeepsLegacyBridge(string version)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync(version);
        using var driver = new CodexCliDriver();

        Assert.Contains(await fixture.RunAsync(driver, fixture.Request("owner-a", "legacy-pipe")),
            item => item.Kind == ProviderStreamEventKind.Completed);

        Assert.Equal(2, fixture.Pids().Length);
        Assert.Equal(["initialize", "initialize", "initialized", "thread/start", "turn/start"], fixture.Frames().Select(Method));
        Assert.Contains(fixture.Arguments(), arg => arg.Contains("mcp_servers.libercode.args=[\"legacy-pipe\"]", StringComparison.Ordinal));
        Assert.False(fixture.Frames().First(frame => Method(frame) == "thread/start").GetProperty("params").TryGetProperty("config", out _));
    }

    [Fact]
    public async Task UnloadFailureRetiresProcessWithoutRepeatingPrompt()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "reject-unload"), "fixture");
        using var driver = new CodexCliDriver();
        Assert.Contains(await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-one")),
            item => item.Kind == ProviderStreamEventKind.Completed);
        var pid = int.Parse(Assert.Single(fixture.Pids()));
        await AssertReapedAsync(pid);
        File.Delete(Path.Combine(fixture.Root, "reject-unload"));

        var continuation = await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-two", resume: "native-fixture"));
        Assert.Contains(continuation, item => item.Kind == ProviderStreamEventKind.Completed);
        Assert.Equal("resume", Assert.Single(continuation, item => item.Kind == ProviderStreamEventKind.StartupPhase).Text);
        Assert.Equal(2, fixture.Pids().Length);
        Assert.Equal(2, fixture.Frames().Count(frame => Method(frame) == "turn/start"));
    }

    [Fact]
    public async Task FreshScopedThreadCannotSilentlyReviveKnownHistoryEvenForSameOwner()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        Assert.Contains(await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-original")),
            item => item.Kind == ProviderStreamEventKind.Completed);

        // The misbehaving test server returns the first native ID again to a new
        // thread/start. The second prompt must not be sent to that old history.
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await fixture.RunAsync(driver, fixture.Request("owner-a", "pipe-fresh")));
        Assert.Equal(2, fixture.Pids().Length);
        Assert.Single(fixture.Frames(), frame => Method(frame) == "turn/start");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MismatchedNativeResumeNeverSendsAPrompt(bool independent)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        var request = fixture.Request("owner-a", "pipe-one", "another-native");
        if (independent) request = request with { Orchestrator = null, ConversationOwnerId = null, CodexThreadReuseScope = null };
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await fixture.RunAsync(driver, request));

        Assert.Single(fixture.Pids());
        Assert.Equal(["initialize", "initialized", "thread/resume"], fixture.Frames().Select(Method));
    }

    [Fact]
    public async Task RetiredParkedBridgeEndsWhileSiblingStaysAndExplicitReregistrationResumesPersistedAnchor()
    {
        if (OperatingSystem.IsWindows()) return;
        using var first = await Fixture.CreateAsync();
        using var peer = await Fixture.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(peer.Root, "native-id"), "native-peer");
        var bridges = new List<RetainedOrchestratorPipe>();
        using var driver = new CodexCliDriver(TimeSpan.FromMinutes(2), createRetainedBridge: server =>
        {
            var bridge = new RetainedOrchestratorPipe(server, listen: false);
            bridges.Add(bridge);
            return bridge;
        });
        using var store = new SqliteOrchestrationEngine(Path.Combine(first.Root, "retirement.db"));
        using var tasks = new DelegationCoordinator(store,
            (_, _) => Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, null)));
        var a = first.Request("owner-a", "unused");
        var b = peer.Request("owner-b", "unused");
        b = b with { Selection = b.Selection with { InstanceId = "fixture-peer-codex" }, CodexThreadReuseScope = "fixture-peer-scope" };
        var aThread = store.CreateThread("fixture", "Fixture", "A", a.Selection);
        var bThread = store.CreateThread("fixture", "Fixture", "B", b.Selection);
        a = Desktop(a, aThread, "first");
        b = Desktop(b, bThread, "peer");
        var aRun = await first.RunAsync(driver, a);
        var bRun = await peer.RunAsync(driver, b);
        Assert.Equal(ProviderStreamEventKind.Completed, aRun[^1].Kind);
        Assert.Equal(ProviderStreamEventKind.Completed, bRun[^1].Kind);
        var native = Assert.Single(aRun, e => e.Kind == ProviderStreamEventKind.SessionIdentity).Text;
        var siblingNative = Assert.Single(bRun, e => e.Kind == ProviderStreamEventKind.SessionIdentity).Text;
        Assert.NotEqual(native, siblingNative);
        Assert.Equal(2, bridges.Count);
        Assert.All(bridges, bridge => Assert.True(bridge.CanReuse));
        var aPid = int.Parse(Assert.Single(first.Pids()));
        var bPid = Assert.Single(peer.Pids());
        var scope = a.CodexThreadReuseScope!;
        store.AppendTurn(aThread.ThreadId, "original local fixture input", "reply", a.Selection,
            execution: new(a.Selection, null, null, SessionScope: scope, SessionId: native,
                Status: ThreadStatus.Completed, NativeSessionConfirmed: true));
        var before = ProviderHandoffPlanner.FindCheckpoint(store.GetThread(aThread.ThreadId)!.Turns, scope);
        Assert.NotNull(before);
        var blocked = ExecutionEnvironmentRoute.Resolve(a.Selection, null, [Instance(b)], []);
        Assert.Equal(ExecutionEnvironmentError.ProviderMissing, blocked.Error);

        var retire = typeof(CodexCliDriver).GetMethod("RetireParkedProviderInstanceAsync");
        if (retire?.Invoke(driver, [a.Selection.InstanceId]) is ValueTask<int> closing)
            Assert.Equal(0, await closing);
        Assert.False(bridges[0].CanReuse);
        Assert.True(bridges[1].CanReuse);
        await AssertReapedAsync(aPid);
        Assert.Equal(before, ProviderHandoffPlanner.FindCheckpoint(store.GetThread(aThread.ThreadId)!.Turns, scope));

        var stillOwned = await peer.RunAsync(driver,
            Desktop(b with { ResumeSessionId = siblingNative, Prompt = "peer continues", RequireExactResume = true }, bThread, "peer-next"));
        Assert.Equal(ProviderStreamEventKind.Completed, stillOwned[^1].Kind);
        Assert.Equal("ready", Assert.Single(stillOwned, e => e.Kind == ProviderStreamEventKind.StartupPhase).Text);
        Assert.Equal(bPid, Assert.Single(peer.Pids()));
        Assert.Single(peer.Frames(), frame => Method(frame) == "thread/start");
        Assert.DoesNotContain(peer.Frames(), frame => Method(frame) == "thread/resume");

        var registeredAgain = ExecutionEnvironmentRoute.Resolve(a.Selection, null, [Instance(a), Instance(b)], []);
        Assert.Equal(a.Selection.InstanceId, registeredAgain.Provider?.InstanceId);
        var preserved = ProviderHandoffPlanner.FindCheckpoint(store.GetThread(aThread.ThreadId)!.Turns, scope)!;
        var restarted = await first.RunAsync(driver,
            Desktop(a with { ResumeSessionId = preserved.SessionId, Prompt = "new content only", RequireExactResume = true }, aThread, "re-registered"));
        Assert.Equal(ProviderStreamEventKind.Completed, restarted[^1].Kind);
        Assert.Equal(native, Assert.Single(restarted, e => e.Kind == ProviderStreamEventKind.SessionIdentity).Text);
        Assert.Equal(2, first.Pids().Distinct().Count());
        Assert.Equal(3, bridges.Count);
        Assert.False(bridges[0].CanReuse);
        Assert.True(bridges[1].CanReuse);
        Assert.True(bridges[2].CanReuse);
        var resumed = Assert.Single(first.Frames(), frame => Method(frame) == "thread/resume").GetProperty("params");
        Assert.Equal(native, resumed.GetProperty("threadId").GetString());
        Assert.Single(first.Frames(), frame => Method(frame) == "thread/start");
        var prompt = first.Frames().Last(frame => Method(frame) == "turn/start").GetProperty("params");
        Assert.Equal("new content only", Assert.Single(prompt.GetProperty("input").EnumerateArray()).GetProperty("text").GetString());

        ProviderTurnRequest Desktop(ProviderTurnRequest request, ThreadRecord thread, string runId)
        {
            var environment = new Dictionary<string, string>(request.Launch!.Environment) { ["HOME"] = request.WorkingDirectory };
            foreach (var key in new[] { "OPENAI_API_KEY", "OPENAI_BASE_URL", "CODEX_API_KEY", "CODEX_API_BASE_URL",
                "CODEX_ACCESS_TOKEN", "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" })
                environment[key] = "";
            return request with
            {
                Launch = request.Launch with { Environment = environment },
                Orchestrator = new("/fixture/libercode", ["--mcp-bridge", "unused-fixture"]),
                CodexOrchestrator = new(store, tasks, () => [], new(thread, runId, request.WorkingDirectory))
            };
        }

        static ProviderInstanceInfo Instance(ProviderTurnRequest request) => new(request.Selection.InstanceId,
            request.Selection.Driver, "Same fixture name", "", true, true, [], request.Configuration);
    }

    [Fact]
    public async Task RetiredDuringParkedDisposalCannotRentFromTheOldInstanceGeneration()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        var afterDisposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDisposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var driver = new CodexCliDriver(TimeSpan.FromSeconds(10), afterParkedDisposal: async ct =>
        {
            afterDisposal.TrySetResult();
            await releaseDisposal.Task.WaitAsync(ct);
        });
        var request = fixture.Request("owner-a", "unused");
        var environment = new Dictionary<string, string>(request.Launch!.Environment) { ["HOME"] = fixture.Root };
        foreach (var key in new[] { "OPENAI_API_KEY", "OPENAI_BASE_URL", "CODEX_API_KEY", "CODEX_API_BASE_URL",
                     "CODEX_ACCESS_TOKEN", "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" })
            environment[key] = "";
        request = request with { Launch = request.Launch with { Environment = environment } };

        var opened = await fixture.RunAsync(driver, request);
        Assert.Equal(ProviderStreamEventKind.Completed, opened[^1].Kind);
        var anchor = Assert.Single(opened, item => item.Kind == ProviderStreamEventKind.SessionIdentity).Text;
        var originalPid = Assert.Single(fixture.Pids());
        // Changing scope forces disposal of the old parked lease before the second rent lock.
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "native-id"), "native-old-request-must-not-bind");
        var obsolete = fixture.RunAsync(driver, request with
        {
            CodexThreadReuseScope = "different-scope",
            Prompt = "obsolete generation must not send"
        });
        try
        {
            await afterDisposal.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(0, await driver.RetireParkedProviderInstanceAsync(request.Selection.InstanceId));
        }
        finally { releaseDisposal.TrySetResult(); }
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(async () => await obsolete);
        Assert.Equal("提供方实例已退役，未启动旧请求。", refusal.Message);
        Assert.Equal(originalPid, Assert.Single(fixture.Pids()));
        Assert.Single(fixture.Frames(), frame => Method(frame) == "turn/start");

        // Registration is modelled by a fresh permitted request of the same ID.
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "native-id"), anchor);
        var reopened = await fixture.RunAsync(driver, request with
        {
            ResumeSessionId = anchor,
            RequireExactResume = true,
            Prompt = "only the re-registered request"
        });
        Assert.Equal(ProviderStreamEventKind.Completed, reopened[^1].Kind);
        Assert.Equal(2, fixture.Pids().Distinct().Count());
        Assert.Equal(anchor, Assert.Single(fixture.Frames(), frame => Method(frame) == "thread/resume")
            .GetProperty("params").GetProperty("threadId").GetString());
        Assert.Equal(2, fixture.Frames().Count(frame => Method(frame) == "turn/start"));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task OnlyExplicitStopInterruptsTheExactAcknowledgedQueuedTurn(bool explicitlyStopped, bool acknowledged)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        using var driver = new CodexCliDriver();
        using var hard = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop = new CancellationTokenSource();
        string Marker(string name) => Path.Combine(fixture.Root, name);
        File.WriteAllText(Marker("queued-stop"), "");
        if (explicitlyStopped && !acknowledged) File.WriteAllText(Marker("reject-interrupt"), "");
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new List<ProviderStreamEvent>();
        var request = fixture.Request("queued-stop-owner", "unused") with
        { Orchestrator = null, ExplicitCodexStop = stop.Token };
        var run = ReadEvents();
        try
        {
            await released.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (!explicitlyStopped)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
                Assert.DoesNotContain(fixture.Frames(), IsInterrupt);
                return;
            }
            try { await run.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException)
            {
                Assert.Fail("Codex must send an interrupt and settle after the exact queued turn starts.");
            }
            Assert.Single(fixture.Frames(), frame => Method(frame) == "turn/start");
            var interrupt = Assert.Single(fixture.Frames(), IsInterrupt).GetProperty("params");
            Assert.Equal("native-fixture", interrupt.GetProperty("threadId").GetString());
            Assert.Equal("turn-1", interrupt.GetProperty("turnId").GetString());
            var terminal = Assert.Single(events, evt => evt.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error);
            Assert.Equal(ProviderStreamEventKind.Error, terminal.Kind);
            Assert.Equal(acknowledged, terminal.ExplicitCodexStopConfirmed);
            if (acknowledged) Assert.Equal("turn-1", terminal.NativeTurnId);
        }
        finally
        {
            hard.Cancel();
            try { await run; } catch (OperationCanceledException) when (hard.IsCancellationRequested) { }
        }

        async Task ReadEvents()
        {
            try
            {
                await foreach (var evt in driver.ExecuteTurnAsync(request, hard.Token))
                {
                    events.Add(evt);
                    if (evt.Kind == ProviderStreamEventKind.SessionIdentity)
                    {
                        Assert.Equal("native-fixture", evt.Text);
                        Assert.Equal("turn-1", evt.NativeTurnId);
                        if (!explicitlyStopped)
                        {
                            hard.Cancel();
                            released.TrySetResult();
                            continue;
                        }
                        stop.Cancel();
                        File.WriteAllText(Marker("stop-requested"), "");
                    }
                    if (evt is { Kind: ProviderStreamEventKind.TextDelta, Text: "foreign-start-processed" })
                    {
                        Assert.DoesNotContain(fixture.Frames(), IsInterrupt);
                        File.WriteAllText(Marker("release-start"), "");
                        released.TrySetResult();
                    }
                }
            }
            catch (Exception ex) { released.TrySetException(ex); throw; }
        }

        static bool IsInterrupt(JsonElement frame) => Method(frame) == "turn/interrupt";
    }

    [Theory]
    [InlineData("before")]
    [InlineData("during")]
    public async Task ProjectsOnlyExactThreadMcpStartupFailuresWithoutStartingLogin(string timing)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        File.WriteAllText(Path.Combine(fixture.Root, "mcp-startup-timing"), timing);
        using var driver = new CodexCliDriver();
        var events = await fixture.RunAsync(driver, fixture.Request("mcp-startup-owner", "use example_mcp") with { Orchestrator = null });
        Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.SessionIdentity && evt.Text == "native-fixture");
        Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.Completed);
        var notices = events.Where(evt => evt.CodexMcpStartup is not null).ToArray();
        Assert.Equal(new[] { new CodexMcpStartupNotice("example_mcp", false), new CodexMcpStartupNotice("login_mcp", true) },
            notices.Select(evt => evt.CodexMcpStartup!));
        Assert.Equal(new[] { "MCP server example_mcp failed to start", "MCP server login_mcp failed to start" },
            notices.Select(evt => evt.Text));
        Assert.All(events, evt => Assert.DoesNotContain("UNTRUSTED-FIXTURE", evt.Text + evt.Detail, StringComparison.Ordinal));
        var calls = fixture.Frames().Select(Method).ToArray();
        Assert.Single(calls, method => method == "turn/start");
        Assert.DoesNotContain(calls, method => method?.Contains("login", StringComparison.OrdinalIgnoreCase) == true);
        Assert.Single(fixture.Pids());
    }

    [Fact]
    public async Task CompletedTurnKeepsOneAsynchronousMessageQuestionWithoutChangingUsage()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        File.WriteAllText(Path.Combine(fixture.Root, "async-message-question"), "");
        using var driver = new CodexCliDriver();
        var stream = await fixture.RunAsync(driver, fixture.Request("async-question-owner", "unused") with { Orchestrator = null });
        var identity = Assert.Single(stream, evt => evt.Kind == ProviderStreamEventKind.SessionIdentity);
        Assert.Equal("native-fixture", identity.Text);
        Assert.Equal("turn-1", identity.NativeTurnId);
        var terminal = Assert.Single(stream, evt => evt.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error);
        Assert.Equal(ProviderStreamEventKind.Completed, terminal.Kind);
        var counts = new CodexTokenCounts(10, 2, 5, 1);
        Assert.Equal(new CodexTurnUsage(counts, counts, counts, 200_000, true), terminal.CodexUsage);
        var questionEvents = stream.Where(evt => evt.Kind == ProviderStreamEventKind.CodexAsyncQuestion).ToArray();
        Assert.True(questionEvents.Length == 1, "the finished native turn keeps exactly one owned asynchronous message choice");
        var observed = questionEvents[0];
        Assert.DoesNotContain(stream, evt => evt.Kind is ProviderStreamEventKind.TextDelta or ProviderStreamEventKind.UserQuestionRequired);
        Assert.True(stream.IndexOf(identity) < stream.IndexOf(observed) && stream.IndexOf(observed) < stream.IndexOf(terminal));
        var question = Assert.IsType<CodexAsyncQuestion>(observed.CodexAsyncQuestion);
        Assert.Equal(("native-fixture", "turn-1", "async-question-item"), (question.NativeThreadId, question.NativeTurnId, question.NativeItemId));
        var choice = Assert.Single(question.Questions);
        Assert.Equal("Which branch?", choice.Title);
        Assert.Equal(new[] { "main", "dev" }, choice.Options);
        var frames = fixture.Frames();
        Assert.All(frames, frame => Assert.True(frame.TryGetProperty("method", out _), "no response is written for the async offer"));
        Assert.Equal(new[] { "initialize", "initialized", "thread/start", "turn/start" }, frames.Select(Method));
        Assert.Single(fixture.Pids());
    }

    private static string? Method(JsonElement frame) => frame.GetProperty("method").GetString();
    private static string[] BridgeArgs(JsonElement frame) =>
        frame.GetProperty("params").GetProperty("config").GetProperty("mcp_servers.libercode").GetProperty("args")
            .EnumerateArray().Select(item => item.GetString() ?? "").ToArray();

    private static async Task AssertReapedAsync(int pid)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            using var process = Process.GetProcessById(pid);
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (ArgumentException) { } // Already reaped.
    }

    [Fact]
    public async Task ReverseFileApprovalsDescribeOnlyTheirOwnExactPatch()
    {
        if (OperatingSystem.IsWindows()) return;

        using var fixture = await Fixture.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "reverse-file-approvals"), "");
        using var driver = new CodexCliDriver();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var seen = new List<string>();
        var terminal = new List<ProviderStreamEvent>();

        await foreach (var item in driver.ExecuteTurnAsync(
            fixture.Request("owner-file-approval", "bridge-file-approval"), deadline.Token))
        {
            if (item.Kind == ProviderStreamEventKind.ApprovalRequired)
            {
                var approval = Assert.IsType<ProviderApproval>(item.Approval);
                Assert.Equal("Codex · File change", approval.Tool);
                seen.Add(approval.Action);
                // The inert process only records the response; it never changes a project file.
                Assert.True(approval.TryDecide(seen.Count == 1 ? ProviderApprovalDecision.Deny : ProviderApprovalDecision.AllowOnce));
            }
            if (item.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error)
                terminal.Add(item);
        }

        Assert.Equal(ProviderStreamEventKind.Completed, Assert.Single(terminal).Kind);
        var replies = File.ReadAllLines(Path.Combine(fixture.Root, "file-approval-replies")).Select(line =>
        {
            using var json = JsonDocument.Parse(line);
            var frame = json.RootElement;
            return (frame.GetProperty("id").GetInt32(), frame.GetProperty("result").GetProperty("decision").GetString());
        }).ToArray();
        Assert.Collection(replies, first => Assert.Equal((0, "decline"), first), second => Assert.Equal((1, "accept"), second));
        Assert.Equal(new[]
        {
            "update /w/b.ts",
            "add /w/a.ts\nupdate /w/c.ts -> /w/d.ts\ndelete /w/e.ts"
        }, seen);
    }

    private sealed class Fixture(DirectoryInfo directory, string executable) : IDisposable
    {
        public string Root => directory.FullName;
        public string[] Pids() => File.ReadAllLines(Path.Combine(Root, "pids"));
        public string[] Arguments() => File.ReadAllLines(Path.Combine(Root, "argv"));
        public JsonElement[] Frames() => File.ReadAllLines(Path.Combine(Root, "frames")).Select(line =>
        {
            using var document = JsonDocument.Parse(line);
            return document.RootElement.Clone();
        }).ToArray();

        public ProviderTurnRequest Request(string owner, string bridge, string? resume = null,
            RuntimeMode policy = RuntimeMode.ApprovalRequired) =>
            new(Root, "synthetic fixture", new("fixture-codex", ProviderDriverKind.Codex, "fixture-model", ""),
                policy, InteractionMode.Default,
                new ProviderLaunch(executable, [], new Dictionary<string, string> { ["CODEX_HOME"] = Root }),
                new ProviderConfiguration(BinaryPath: executable, HomePath: Root), ResumeSessionId: resume,
                Orchestrator: new("/fixture/libercode", [bridge]), ConversationOwnerId: owner, CodexThreadReuseScope: "fixture-scope");

        public async Task<List<ProviderStreamEvent>> RunAsync(CodexCliDriver driver, ProviderTurnRequest request)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var events = new List<ProviderStreamEvent>();
            await foreach (var item in driver.ExecuteTurnAsync(request, deadline.Token))
                events.Add(item);
            return events;
        }

        public static async Task<Fixture> CreateAsync(string version = "0.156.1")
        {
            var root = Directory.CreateTempSubdirectory("libercode-live-codex-");
            try
            {
                var executable = Path.Combine(root.FullName, "codex-free-fixture");
                await File.WriteAllTextAsync(Path.Combine(root.FullName, "version"), version);
                await ExecutableFixture.WriteAsync(executable, """
                    #!/bin/sh
                    printf '%s\n' "$$" >> "$CODEX_HOME/pids"
                    printf '%s\n' "$@" >> "$CODEX_HOME/argv"
                    version=$(cat "$CODEX_HOME/version")
                    turn=0
                    mcp_timing=
                    if [ -f "$CODEX_HOME/mcp-startup-timing" ]; then mcp_timing=$(cat "$CODEX_HOME/mcp-startup-timing"); fi
                    emit_mcp_startup() {
                      printf '{"method":"mcpServer/startupStatus/updated","params":{"threadId":"%s","name":"example_mcp","status":"starting","error":null,"failureReason":null}}\n' "$native"
                      printf '%s\n' '{"method":"mcpServer/startupStatus/updated","params":{"threadId":"other-native","name":"foreign_mcp","status":"failed","error":"UNTRUSTED-FIXTURE"}}'
                      printf '%s\n' '{"method":"mcpServer/startupStatus/updated","params":{"name":"unscoped_mcp","status":"failed","error":"UNTRUSTED-FIXTURE"}}'
                      printf '{"method":"mcpServer/startupStatus/updated","params":{"threadId":"%s","name":"example_mcp","status":"failed","error":"UNTRUSTED-FIXTURE handshake failed","failureReason":null}}\n' "$native"
                      printf '{"method":"mcpServer/startupStatus/updated","params":{"threadId":"%s","name":"login_mcp","status":"failed","error":"The login_mcp MCP server is not logged in. Run `codex mcp login login_mcp`.","failureReason":null}}\n' "$native"
                    }
                    wait_marker() {
                      tries=0
                      until [ -f "$CODEX_HOME/$1" ]; do
                        tries=$((tries + 1))
                        [ "$tries" -le 250 ] || exit 74
                        sleep 0.02
                      done
                    }
                    while IFS= read -r line; do
                      printf '%s\n' "$line" >> "$CODEX_HOME/frames"
                      id=${line#*\"id\":}; id=${id%%,*}
                      case "$line" in
                        *'"method":"initialize"'*)
                          printf '{"id":%s,"result":{"userAgent":"fixture/%s"}}\n' "$id" "$version" ;;
                        *'"method":"initialized"'*) ;;
                        *'"method":"thread/start"'*|*'"method":"thread/resume"'*)
                          native=native-fixture
                          if [ -f "$CODEX_HOME/native-id" ]; then native=$(cat "$CODEX_HOME/native-id"); fi
                          [ "$mcp_timing" != before ] || emit_mcp_startup
                          printf '{"id":%s,"result":{"thread":{"id":"%s"}}}\n' "$id" "$native" ;;
                        *'"method":"thread/goal/get"'*)
                          printf '{"id":%s,"result":{"goal":{"status":"paused","objective":"Fixture goal"}}}\n' "$id" ;;
                        *'"method":"thread/goal/clear"'*)
                          printf '{"id":%s,"result":{"cleared":true}}\n' "$id" ;;
                        *'"method":"thread/goal/set"'*'"status":"active"'*)
                          printf '{"id":%s,"result":{"goal":{"status":"active"}}}\n' "$id"
                          printf '{"method":"turn/started","params":{"threadId":"%s","turn":{"id":"goal-next"}}}\n' "$native"
                          printf '{"method":"thread/goal/updated","params":{"threadId":"%s","goal":{"status":"complete"}}}\n' "$native"
                          printf '{"method":"turn/completed","params":{"threadId":"%s","turn":{"id":"goal-next","status":"completed"}}}\n' "$native" ;;
                        *'"method":"thread/goal/set"'*)
                          printf '{"id":%s,"result":{"goal":{"status":"paused"}}}\n' "$id" ;;
                        *'"method":"thread/compact/start"'*)
                          printf '%s\n' '{"method":"turn/started","params":{"threadId":"foreign-fixture","turn":{"id":"foreign-turn"}}}'
                          printf '{"id":%s,"result":{}}\n' "$id"
                          printf '{"method":"turn/started","params":{"threadId":"%s","turn":{"id":"compact-fixture","status":"inProgress"}}}\n' "$native"
                          printf '%s\n' '{"method":"item/completed","params":{"threadId":"foreign-fixture","turnId":"compact-fixture","item":{"id":"foreign-item","type":"contextCompaction"}}}'
                          printf '{"method":"item/started","params":{"threadId":"%s","turnId":"different-turn","item":{"id":"old-run-item","type":"contextCompaction"}}}\n' "$native"
                          printf '{"method":"item/started","params":{"threadId":"%s","item":{"id":"unscoped-item","type":"contextCompaction"}}}\n' "$native"
                          printf '{"method":"item/started","params":{"threadId":"%s","turnId":"compact-fixture","item":{"id":"compact-item","type":"contextCompaction"}}}\n' "$native"
                          printf '{"method":"item/completed","params":{"threadId":"%s","turnId":"compact-fixture","item":{"id":"compact-item","type":"contextCompaction"}}}\n' "$native"
                          printf '{"method":"turn/completed","params":{"threadId":"%s","turn":{"id":"compact-fixture","status":"completed"}}}\n' "$native" ;;
                        *'"method":"turn/interrupt"'*)
                          if [ -f "$CODEX_HOME/reject-interrupt" ]; then
                            printf '{"id":%s,"error":{"code":-32603,"message":"synthetic interrupt refused"}}\n' "$id"
                          else
                            printf '{"id":%s,"result":{}}\n' "$id"
                          fi
                          printf '{"method":"turn/completed","params":{"threadId":"%s","turn":{"id":"turn-%s","status":"interrupted"}}}\n' "$native" "$turn" ;;
                        *'"method":"turn/start"'*)
                          turn=$((turn + 1))
                          if [ -f "$CODEX_HOME/reverse-file-approvals" ]; then
                            printf '{"id":%s,"result":{"turn":{"id":"turn-%s","status":"inProgress"}}}\n' "$id" "$turn"
                            printf '{"method":"turn/started","params":{"threadId":"%s","turn":{"id":"turn-%s","status":"inProgress"}}}\n' "$native" "$turn"
                            emit_patch() {
                              printf '{"method":"item/%s","params":{"threadId":"%s","turnId":"%s","item":{"type":"fileChange","id":"%s","changes":%s}}}\n' "$1" "$2" "$3" "$4" "$5"
                            }
                            issue_approval() {
                              printf '{"id":%s,"method":"item/fileChange/requestApproval","params":{"threadId":"%s","turnId":"turn-%s","itemId":"%s","startedAtMs":2,"reason":null,"grantRoot":null}}\n' "$1" "$native" "$turn" "$2"
                              IFS= read -r reply || exit 81
                              printf '%s\n' "$reply" >> "$CODEX_HOME/file-approval-replies"
                            }
                            patch_a='[{"path":"/w/c.ts","kind":{"type":"update","move_path":"/w/d.ts"},"diff":"@@"},{"path":"/w/e.ts","kind":{"type":"delete"},"diff":"gone"},{"path":"/w/a.ts","kind":{"type":"add"},"diff":"export {};"}]'
                            patch_b='[{"path":"/w/b.ts","kind":{"type":"update","move_path":null},"diff":"@@"}]'
                            foreign='[{"path":"/w/FOREIGN-MUST-NOT-APPEAR.ts","kind":{"type":"delete"},"diff":"ignored"}]'
                            emit_patch started "$native" "turn-$turn" patch-a "$patch_a"
                            emit_patch started "$native" "turn-$turn" patch-b "$patch_b"
                            emit_patch started foreign-native "turn-$turn" patch-a "$foreign"
                            emit_patch started "$native" foreign-turn patch-b "$foreign"
                            issue_approval 0 patch-b
                            emit_patch completed "$native" "turn-$turn" patch-b "$patch_b"
                            issue_approval 1 patch-a
                            emit_patch completed "$native" "turn-$turn" patch-a "$patch_a"
                            printf '{"method":"turn/completed","params":{"threadId":"%s","turn":{"id":"turn-%s","status":"completed"}}}\n' "$native" "$turn"
                            continue
                          fi
                          if [ -f "$CODEX_HOME/async-message-question" ]; then
                            printf '{"id":%s,"result":{"turn":{"id":"turn-%s","status":"inProgress"}}}\n' "$id" "$turn"
                            printf '{"method":"turn/started","params":{"threadId":"%s","turn":{"id":"turn-%s","status":"inProgress"}}}\n' "$native" "$turn"
                            emit_async_question() {
                              printf '{"method":"item/completed","params":{"threadId":"%s","turnId":"%s","item":{"type":"agentMessage","id":"async-question-item","text":"Which branch?","delivery":"async","questions":[{"title":"Which branch?","options":["main","dev"]}]}}}\n' "$1" "$2"
                            }
                            printf '{"id":42,"method":"item/completed","params":{"threadId":"%s","turnId":"turn-%s","item":{"type":"agentMessage","id":"not-a-request","text":"No response","delivery":"async","questions":[{"title":"Ignored","options":["main"]}]}}}\n' "$native" "$turn"
                            printf '{"method":"item/completed","params":{"threadId":"%s","turnId":"turn-%s","item":{"type":"agentMessage","id":"async-question-item","text":"MALFORMED-SENTINEL","delivery":"async","questions":{"title":"Malformed"}}}}\n' "$native" "$turn"
                            emit_async_question foreign-native "turn-$turn"
                            emit_async_question "$native" foreign-turn
                            emit_async_question "$native" "turn-$turn"
                            emit_async_question "$native" "turn-$turn"
                            counts='{"totalTokens":15,"inputTokens":10,"cachedInputTokens":2,"outputTokens":5,"reasoningOutputTokens":1}'
                            printf '{"method":"thread/tokenUsage/updated","params":{"threadId":"%s","turnId":"turn-%s","tokenUsage":{"total":%s,"last":%s,"modelContextWindow":200000}}}\n' "$native" "$turn" "$counts" "$counts"
                            printf '{"method":"turn/completed","params":{"threadId":"%s","turn":{"id":"turn-%s","status":"completed"}}}\n' "$native" "$turn"
                            continue
                          fi
                          if [ -n "$mcp_timing" ]; then
                            printf '{"id":%s,"result":{"turn":{"id":"turn-%s","status":"inProgress"}}}\n' "$id" "$turn"
                            printf '{"method":"turn/started","params":{"threadId":"%s","turn":{"id":"turn-%s","status":"inProgress"}}}\n' "$native" "$turn"
                            [ "$mcp_timing" != during ] || emit_mcp_startup
                            printf '{"method":"turn/completed","params":{"threadId":"%s","turn":{"id":"turn-%s","status":"completed"}}}\n' "$native" "$turn"
                            continue
                          fi
                          if [ -f "$CODEX_HOME/queued-stop" ]; then
                            printf '{"id":%s,"result":{"turn":{"id":"turn-%s","status":"inProgress","startedAt":null}}}\n' "$id" "$turn"
                            wait_marker stop-requested
                            printf '{"method":"turn/started","params":{"threadId":"other-fixture","turn":{"id":"turn-%s","status":"inProgress"}}}\n' "$turn"
                            printf '{"method":"turn/started","params":{"threadId":"%s","turn":{"id":"other-turn","status":"inProgress"}}}\n' "$native"
                            printf '{"method":"item/agentMessage/delta","params":{"threadId":"%s","turnId":"turn-%s","itemId":"fixture-barrier","delta":"foreign-start-processed"}}\n' "$native" "$turn"
                            wait_marker release-start
                            printf '{"method":"turn/started","params":{"threadId":"%s","turn":{"id":"turn-%s","status":"inProgress"}}}\n' "$native" "$turn"
                            printf '{"method":"turn/started","params":{"threadId":"%s","turn":{"id":"turn-%s","status":"inProgress"}}}\n' "$native" "$turn"
                            continue
                          fi
                          printf '{"id":%s,"result":{"turn":{"id":"turn-%s"}}}\n' "$id" "$turn"
                          if [ -f "$CODEX_HOME/hook-mode" ]; then
                            hook_mode=$(cat "$CODEX_HOME/hook-mode")
                            hook_thread="$native"
                            hook_turn="\"turn-$turn\""
                            hook_status=interrupted
                            hook_entry=stop
                            case "$hook_mode" in
                              wrong-thread) hook_thread=other-fixture ;;
                              wrong-turn) hook_turn='"other-turn"' ;;
                              unscoped) hook_turn=null ;;
                              warning) hook_entry=warning ;;
                              failed) hook_status=failed ;;
                              completed-turn) hook_status=completed ;;
                            esac
                            printf '{"method":"hook/completed","params":{"threadId":"%s","turnId":%s,"run":{"id":"checkpoint-hook","status":"stopped","eventName":"preCompact","source":"project","entries":[{"kind":"warning","text":"unrelated diagnostic"},{"kind":"%s","text":"Save a checkpoint before compacting."}]}}}\n' "$hook_thread" "$hook_turn" "$hook_entry"
                            printf '{"method":"turn/completed","params":{"threadId":"%s","turn":{"id":"turn-%s","status":"%s"}}}\n' "$native" "$turn" "$hook_status"
                            continue
                          fi
                          if [ -f "$CODEX_HOME/close-event-stream" ]; then
                            printf '%s\n' 'PRIVATE-FIXTURE: inert stderr' >&2
                            if [ "$(cat "$CODEX_HOME/close-event-stream")" = 'stay-alive' ]; then
                              exec 1>&-
                              exec sleep 12
                            fi
                            exit 73
                          fi
                          if [ -f "$CODEX_HOME/usage" ]; then
                            usage=$(cat "$CODEX_HOME/usage")
                            totals='{"inputTokens":110,"cachedInputTokens":40,"outputTokens":22,"reasoningOutputTokens":4}'
                            last='{"inputTokens":10,"cachedInputTokens":0,"outputTokens":2,"reasoningOutputTokens":0}'
                            case "$usage" in
                              t3-resumed)
                                totals='{"inputTokens":1010,"cachedInputTokens":505,"outputTokens":102,"reasoningOutputTokens":0}'
                                last='{"inputTokens":10,"cachedInputTokens":5,"outputTokens":2,"reasoningOutputTokens":0}' ;;
                              t3-compaction-reset)
                                totals='{"inputTokens":100,"cachedInputTokens":40,"outputTokens":20,"reasoningOutputTokens":0}'
                                last="$totals" ;;
                            esac
                            notify_usage() {
                              printf '{"method":"thread/tokenUsage/updated","params":{"threadId":"%s","turnId":"%s","tokenUsage":{"total":%s,"last":%s,"modelContextWindow":258400}}}\n' "$1" "$2" "$totals" "$last"
                            }
                            notify_usage foreign-thread "turn-$turn"
                            notify_usage "$native" "prior-turn"
                            if [ "$usage" != replay-only ]; then
                              notify_usage "$native" "turn-$turn"
                            fi
                            if [ "$usage" = initial ]; then
                              totals='{"inputTokens":125,"cachedInputTokens":52,"outputTokens":25,"reasoningOutputTokens":4}'
                              last='{"inputTokens":15,"cachedInputTokens":12,"outputTokens":3,"reasoningOutputTokens":0}'
                              notify_usage "$native" "turn-$turn"
                              notify_usage "$native" "turn-$turn"
                            fi
                            case "$usage" in
                              t3-resumed)
                                notify_usage "$native" "turn-$turn"
                                printf '{"method":"item/started","params":{"threadId":"foreign-thread","turnId":"turn-%s","item":{"type":"collabAgentToolCall","id":"foreign-spawn","tool":"spawnAgent","receiverThreadIds":["unrelated-child"]}}}\n' "$turn"
                                totals='{"inputTokens":1030,"cachedInputTokens":515,"outputTokens":108,"reasoningOutputTokens":0}'
                                last='{"inputTokens":20,"cachedInputTokens":10,"outputTokens":6,"reasoningOutputTokens":0}'
                                notify_usage "$native" "turn-$turn" ;;
                              t3-compaction-reset)
                                totals='{"inputTokens":20,"cachedInputTokens":5,"outputTokens":3,"reasoningOutputTokens":0}'
                                last="$totals"
                                notify_usage "$native" "turn-$turn"
                                printf '{"method":"item/started","params":{"threadId":"%s","turnId":"turn-%s","item":{"type":"collabAgentToolCall","id":"current-spawn","tool":"spawnAgent","receiverThreadIds":["owned-child"]}}}\n' "$native" "$turn" ;;
                            esac
                          fi
                          printf '{"method":"item/agentMessage/delta","params":{"threadId":"foreign-thread","turnId":"turn-%s","itemId":"foreign","delta":"must not leak"}}\n' "$turn"
                          if [ -f "$CODEX_HOME/mcp-tool" ]; then
                            printf '{"method":"item/started","params":{"threadId":"%s","turnId":"wrong-turn","item":{"type":"mcpToolCall","id":"wrong-item","server":"libercode","tool":"orchestrator_capabilities","arguments":{}}}}\n' "$native"
                          fi
                          if [ -f "$CODEX_HOME/ordinary-compaction-items" ]; then
                            printf '{"method":"item/started","params":{"threadId":"%s","turnId":"turn-%s","item":{"type":"contextCompaction","id":"ordinary-compact"}}}\n' "$native" "$turn"
                            printf '{"method":"item/completed","params":{"threadId":"%s","turnId":"turn-%s","item":{"type":"contextCompaction","id":"ordinary-compact"}}}\n' "$native" "$turn"
                          fi
                          printf '{"method":"item/agentMessage/delta","params":{"threadId":"%s","turnId":"turn-%s","itemId":"reply","delta":"current reply"}}\n' "$native" "$turn"
                          if [ -f "$CODEX_HOME/mcp-tool" ]; then
                            while [ ! -f "$CODEX_HOME/allow-tool" ]; do sleep 0.02; done
                            printf '{"method":"item/started","params":{"threadId":"%s","turnId":"turn-%s","item":{"type":"mcpToolCall","id":"current-item","server":"libercode","tool":"orchestrator_capabilities","arguments":{}}}}\n' "$native" "$turn"
                            while [ ! -f "$CODEX_HOME/tool-received" ]; do sleep 0.02; done
                            printf '{"method":"item/completed","params":{"threadId":"%s","turnId":"turn-%s","item":{"type":"mcpToolCall","id":"current-item","server":"libercode","tool":"orchestrator_capabilities","arguments":{}}}}\n' "$native" "$turn"
                          fi
                          if [ -f "$CODEX_HOME/fail-turn" ]; then
                            printf '{"method":"turn/completed","params":{"threadId":"%s","turn":{"id":"turn-%s","status":"failed","error":{"message":"503"}}}}\n' "$native" "$turn"
                          else
                            printf '{"method":"turn/completed","params":{"threadId":"%s","turn":{"id":"turn-%s","status":"completed"}}}\n' "$native" "$turn"
                          fi ;;
                        *'"method":"thread/unsubscribe"'*)
                          if [ -f "$CODEX_HOME/reject-unload" ]; then
                            printf '{"id":%s,"result":{"status":"notSubscribed"}}\n' "$id"
                          elif [ -f "$CODEX_HOME/absent-unload" ]; then
                            printf '{"id":%s,"result":{"status":"notLoaded"}}\n' "$id"
                          elif [ "$turn" = 1 ]; then
                            printf '{"id":%s,"result":{"status":"unsubscribed"}}\n' "$id"
                            printf '{"method":"thread/closed","params":{"threadId":"%s"}}\n' "$native"
                          else
                            printf '{"method":"thread/closed","params":{"threadId":"%s"}}\n' "$native"
                            printf '{"id":%s,"result":{"status":"unsubscribed"}}\n' "$id"
                          fi ;;
                        *) exit 18 ;;
                      esac
                    done
                    """ + "\n");
                return new(root, executable);
            }
            catch
            {
                root.Delete(recursive: true);
                throw;
            }
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
