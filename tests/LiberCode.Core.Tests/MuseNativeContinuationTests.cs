using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MuseNativeContinuationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-muse-native-");
    private readonly ModelSelection _selection = new("muse-fixture", ProviderDriverKind.Muse, "muse-default", "high");

    [Fact]
    public async Task RealRouterContinuesTheExactSqliteSessionAcrossRestartAndModelChange()
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await PrepareAsync();
        var db = Path.Combine(_root.FullName, "fixture.db");
        var scope = ProviderSetup.MuseNativeResumeScope("instance-cwd-route", launch, RuntimeMode.Auto, InteractionMode.Default, _root.FullName)!;
        var firstRequest = Request(launch);
        string session;
        string threadId;
        using (var router = new ProviderRouter())
        using (var store = new SqliteOrchestrationEngine(db))
        {
            var thread = store.CreateThread("project", "Fixture", "Muse conversation", _selection);
            threadId = thread.ThreadId;
            var frames = await RunAsync(router, firstRequest with { ConversationOwnerId = threadId });
            session = Assert.Single(frames, f => f.Kind == ProviderStreamEventKind.SessionIdentity).Text;
            Assert.Equal('7', session[14]); // MSP UUIDv7
            Assert.Equal(["starting", "ready"], PhaseNames(frames));
            Assert.Contains(frames, f => f.Kind == ProviderStreamEventKind.Completed);
            store.AppendTurn(threadId, "First prompt", "First provider response", _selection,
                execution: new(_selection, null, null, scope, session, ThreadStatus.Completed, false, true,
                    NativeSessionConfirmed: true));
        }
        using var reopenedRouter = new ProviderRouter();
        using var reopenedStore = new SqliteOrchestrationEngine(db);
        var history = reopenedStore.GetThread(threadId)!.Turns;
        var checkpoint = ProviderHandoffPlanner.FindCheckpoint(history, scope);
        var handoff = ProviderHandoffPlanner.Plan(history, scope, checkpoint);
        Assert.Equal(session, handoff.NativeSessionId);
        Assert.Null(handoff.Context);
        Assert.Null(ProviderHandoffPlanner.FindCheckpoint(history,
            ProviderSetup.MuseNativeResumeScope("instance-cwd-route", launch, RuntimeMode.FullAccess, InteractionMode.Default, _root.FullName)!));
        Assert.Null(ProviderHandoffPlanner.FindCheckpoint(history,
            ProviderSetup.MuseNativeResumeScope("another-instance-cwd-route", launch, RuntimeMode.Auto, InteractionMode.Default, _root.FullName)!));
        var second = await RunAsync(reopenedRouter, firstRequest with
        {
            Prompt = "Second prompt only", ConversationOwnerId = threadId, ResumeSessionId = handoff.NativeSessionId,
            RequireExactResume = true, Selection = _selection with { ModelId = "muse-other", Effort = "max" }
        });
        Assert.Equal(["resume", "ready"], PhaseNames(second));
        Assert.Equal(session, Assert.Single(second, f => f.Kind == ProviderStreamEventKind.SessionIdentity).Text);
        Assert.Equal("fixture response", Assert.Single(second, f => f.Kind == ProviderStreamEventKind.TextDelta).Text);
        Assert.Contains(second, f => f.Kind == ProviderStreamEventKind.Completed);
        var log = ReadTrace();
        Assert.Equal(["initialize", "initialized", "session/start", "turn/start",
            "initialize", "initialized", "session/resume", "session/setApprovalMode", "session/setModel", "turn/start"],
            log.Select(Method));
        var resume = log[6].GetProperty("params");
        Assert.Equal(session, resume.GetProperty("sessionId").GetString());
        Assert.True(resume.GetProperty("excludeItems").GetBoolean());
        Assert.Equal("promptUnmatched", log[7].GetProperty("params").GetProperty("mode").GetString());
        Assert.Equal("muse-other", log[8].GetProperty("params").GetProperty("model").GetProperty("modelId").GetString());
        var secondTurn = log[^1].GetProperty("params");
        Assert.Equal("Second prompt only", secondTurn.GetProperty("input")[0].GetProperty("text").GetString());
        Assert.Equal(_root.FullName, secondTurn.GetProperty("workspaceRoots")[0].GetString());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("foreign")]
    [InlineData("projection")]
    [InlineData("busy")]
    [InlineData("mode-denied")]
    [InlineData("wrong-turn")]
    public async Task NativeFailureIsNotReplayedIntoAReplacement(string scenario)
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await PrepareAsync();
        await File.WriteAllTextAsync(Path.Combine(_root.FullName, "scenario"), scenario);
        using var router = new ProviderRouter();
        var frames = await RunAsync(router, Request(launch) with
        {
            ResumeSessionId = "saved-native", RequireExactResume = true, ConversationOwnerId = "fixture-owner"
        });
        Assert.Equal(["resume"], PhaseNames(frames));
        Assert.Single(frames, f => f.Kind == ProviderStreamEventKind.Error);
        Assert.DoesNotContain(frames, f => f.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.TextDelta);
        if (scenario != "wrong-turn")
            Assert.DoesNotContain(frames, f => f.Kind == ProviderStreamEventKind.SessionIdentity);
        var log = ReadTrace().Select(Method).ToArray();
        Assert.Single(log, method => method == "session/resume");
        Assert.DoesNotContain("session/start", log);
        Assert.Equal(scenario == "wrong-turn" ? 1 : 0, log.Count(method => method == "turn/start"));
    }

    [Theory]
    [InlineData("missing-typed", true)]
    [InlineData("missing-ambiguous", false)]
    [InlineData("wrong-turn", false)]
    [InlineData("missing-no-proof", false)]
    [InlineData("missing-changed-credential", false)]
    [InlineData("missing-lane-mismatch", false)]
    public async Task RecoveryTransfersOnlyVerifiedSameScopeContextAfterTypedMissingReceipt(string scenario, bool recover)
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await PrepareAsync();
        await File.WriteAllTextAsync(Path.Combine(_root.FullName, "scenario"), scenario);
        var proof = Assert.IsType<string>(ProviderSetup.MuseExactCredentialProof(launch));
        Assert.DoesNotContain("fake-muse-key", proof);
        const string scope = "muse-same-instance-and-runtime";
        const string nativeId = "saved-native";
        using var store = new SqliteOrchestrationEngine(Path.Combine(_root.FullName, "fixture.db"));
        var thread = store.CreateThread("project", "Fixture", "Muse conversation", _selection);
        void Add(string text, string runScope, string runId, ThreadStatus status = ThreadStatus.Completed,
            string? savedProof = null) => store.AppendTurn(thread.ThreadId, text, "fixture response", _selection, execution:
                new(_selection, null, null, runScope, runId, status, NativeSessionConfirmed: true,
                    MuseCredentialProof: savedProof ?? proof));
        Add("prior confirmed conversation", scope, nativeId);
        Add("other credential or workspace", "muse-other-account", nativeId);
        Add("other native ID", scope, "other-native");
        Add("failed unconfirmed delivery", scope, nativeId, ThreadStatus.Failed);
        Add("different login in the same home", scope, nativeId, savedProof: "other-proof");
        var history = store.GetThread(thread.ThreadId)!.Turns;
        Assert.Null(ConversationContextHandoff.PlanMuseMissingSessionRecovery(history, "unmatched-route", nativeId, proof));
        var planned = ConversationContextHandoff.PlanMuseMissingSessionRecovery(history, scope, nativeId, proof);
        Assert.True(planned.HasValue);
        var context = planned.GetValueOrDefault().Context;
        Assert.Contains("prior confirmed conversation", context);
        Assert.DoesNotContain("other credential or workspace", context);
        Assert.DoesNotContain("other native ID", context);
        Assert.DoesNotContain("failed unconfirmed delivery", context);
        Assert.DoesNotContain("different login in the same home", context);
        Assert.Null(ConversationContextHandoff.PlanMuseMissingSessionRecovery(history, scope, nativeId, null));
        var credentials = Path.Combine(launch.Environment["XDG_CONFIG_HOME"], "muse", "auth.json");
        if (scenario == "missing-no-proof")
        {
            await File.WriteAllTextAsync(credentials, """{"schema_version":2,"providers":{"meta":{"storage":"keychain"}}}""");
            Assert.Null(ProviderSetup.MuseExactCredentialProof(launch));
        }
        if (scenario == "missing-changed-credential")
        {
            await File.WriteAllTextAsync(credentials, """{"schema_version":1,"providers":{"meta":{"api_key":"other-fixture-key"}}}""");
            Assert.NotEqual(proof, ProviderSetup.MuseExactCredentialProof(launch));
        }
        using var router = new ProviderRouter();
        var frames = await RunAsync(router, Request(launch) with
        {
            Prompt = "Latest message", ResumeSessionId = nativeId, RequireExactResume = true,
            ConversationOwnerId = thread.ThreadId, MuseRecovery = new(nativeId, context + "\n\nLatest message", "Latest message", proof)
        });
        var trace = ReadTrace();
        Assert.Single(trace, frame => Method(frame) == "session/resume");
        if (recover)
        {
            Assert.Equal(["resume", "recover-context", "ready"], PhaseNames(frames));
            var checkedNative = Assert.Single(frames, f => f.Kind == ProviderStreamEventKind.MuseSessionRecovered).Text;
            Assert.NotEqual(nativeId, checkedNative);
            Assert.Contains(frames, f => f.Kind == ProviderStreamEventKind.Completed);
            Assert.Single(trace, frame => Method(frame) == "session/start");
            var sent = Assert.Single(trace, frame => Method(frame) == "turn/start").GetProperty("params");
            Assert.Equal(checkedNative, sent.GetProperty("sessionId").GetString());
            Assert.Equal(context + "\n\nLatest message", sent.GetProperty("input")[0].GetProperty("text").GetString());
            Assert.Equal("Latest message", sent.GetProperty("displayText").GetString());
            var exec = new TurnExecutionInfo(_selection, _selection, ConversationContextHandoff.MuseMissingSessionRecovery,
                scope, checkedNative, ThreadStatus.Completed, ProviderCompletedAt: DateTimeOffset.UtcNow,
                ContextTransferAttached: true, NativeSessionConfirmed: true);
            Assert.Equal(ConversationHandoffState.Completed, ConversationContextHandoff.Committed(exec)?.State);
        }
        else
        {
            Assert.DoesNotContain(frames, frame => frame.Kind == ProviderStreamEventKind.MuseSessionRecovered);
            Assert.DoesNotContain(trace, frame => Method(frame) == "session/start");
            Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.Error);
            Assert.Equal(scenario == "wrong-turn" ? 1 : 0, trace.Count(frame => Method(frame) == "turn/start"));
        }
    }

    [Fact]
    public async Task ExplicitFreshContextStartsANewSessionWithoutDeletingVisibleHistory()
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await PrepareAsync();
        await File.WriteAllTextAsync(Path.Combine(_root.FullName, "scenario"), "missing");
        using var store = new SqliteOrchestrationEngine(Path.Combine(_root.FullName, "fixture.db"));
        var thread = store.CreateThread("project", "Fixture", "Muse conversation", _selection);
        const string original = "saved-native";
        const string archive = "Existing transcript stays visible";
        var scope = ProviderSetup.MuseNativeResumeScope("instance-cwd-route", launch, RuntimeMode.Auto, InteractionMode.Default, _root.FullName)!;
        store.AppendTurn(thread.ThreadId, archive, "Prior answer", _selection,
            execution: new(_selection, null, null, scope, original, ThreadStatus.Completed,
                NativeSessionConfirmed: true));

        using var router = new ProviderRouter();
        var history = store.GetThread(thread.ThreadId)!.Turns;
        var exact = ProviderHandoffPlanner.Plan(history, scope, ProviderHandoffPlanner.FindCheckpoint(history, scope));
        var request = Request(launch) with { ConversationOwnerId = thread.ThreadId, Prompt = "Start here" };
        Assert.Equal(original, exact.NativeSessionId);
        Assert.Contains(await RunAsync(router, request with { ResumeSessionId = exact.NativeSessionId, RequireExactResume = true }),
            f => f.Kind == ProviderStreamEventKind.Error);
        Assert.DoesNotContain(ReadTrace(), frame => Method(frame) == "turn/start");

        // Mirrors the composer '/clear' admission path: intentional next-turn
        // empty context, not deletion of the displayed or durable transcript.
        var fresh = ProviderHandoffPlanner.Plan([], scope, null);
        Assert.Null(fresh.NativeSessionId);
        Assert.Null(fresh.Context);
        var updated = await RunAsync(router, request with { ResumeSessionId = fresh.NativeSessionId });
        var native = Assert.Single(updated, f => f.Kind == ProviderStreamEventKind.SessionIdentity).Text;
        Assert.NotEqual(original, native);
        Assert.Equal(["starting", "ready"], PhaseNames(updated));
        Assert.Contains(updated, f => f.Kind == ProviderStreamEventKind.Completed);
        Assert.Equal("Start here", Assert.Single(ReadTrace(), frame => Method(frame) == "turn/start")
            .GetProperty("params").GetProperty("input")[0].GetProperty("text").GetString());
        Assert.Equal(archive, Assert.Single(store.GetThread(thread.ThreadId)!.Turns).UserMessage);
    }

    [Fact]
    public async Task RepointedWorkspaceAliasCannotReuseTheOriginalRuntimeScope()
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await PrepareAsync();
        var first = _root.CreateSubdirectory("workspace-a");
        var second = _root.CreateSubdirectory("workspace-b");
        var alias = Path.Combine(_root.FullName, "alias");
        Directory.CreateSymbolicLink(alias, first.FullName);
        var original = ProviderSetup.MuseNativeResumeScope("same-lexical-route", launch, RuntimeMode.Auto,
            InteractionMode.Default, alias);
        Directory.Delete(alias);
        Directory.CreateSymbolicLink(alias, second.FullName);
        var current = ProviderSetup.MuseNativeResumeScope("same-lexical-route", launch, RuntimeMode.Auto,
            InteractionMode.Default, alias);
        Assert.NotNull(original);
        Assert.NotNull(current);
        Assert.NotEqual(original, current);
    }

    [Fact]
    public async Task HeldTurnBlocksAnotherOwnerOfTheSameNativeSessionAndTheSameAppThread()
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await PrepareAsync();
        await File.WriteAllTextAsync(Path.Combine(_root.FullName, "scenario"), "held");
        using var router = new ProviderRouter();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var request = Request(launch) with
        {
            ResumeSessionId = "saved-native", RequireExactResume = true, ConversationOwnerId = "fixture-owner"
        };
        await using (var iterator = router.Resolve(ProviderDriverKind.Muse)!.ExecuteTurnAsync(request, deadline.Token).GetAsyncEnumerator())
        {
            while (await iterator.MoveNextAsync() && iterator.Current.Kind != ProviderStreamEventKind.TextDelta) { }
            Assert.Equal(ProviderStreamEventKind.TextDelta, iterator.Current.Kind);
            var competingNative = await RunAsync(router, request with { ConversationOwnerId = "other-owner" });
            var competingThread = await RunAsync(router, request with { ResumeSessionId = null, RequireExactResume = false });
            Assert.Single(competingNative, f => f.Kind == ProviderStreamEventKind.Error);
            Assert.Single(competingThread, f => f.Kind == ProviderStreamEventKind.Error);
            Assert.Single(ReadTrace(), frame => Method(frame) == "turn/start");
        }
        await File.WriteAllTextAsync(Path.Combine(_root.FullName, "scenario"), "ready");
        Assert.Contains(await RunAsync(router, request), f => f.Kind == ProviderStreamEventKind.Completed);
    }

    private ProviderTurnRequest Request(ProviderLaunch launch) =>
        new(_root.FullName, "First prompt", _selection, RuntimeMode.Auto, InteractionMode.Default, launch);

    private async Task<ProviderLaunch> PrepareAsync()
    {
        var script = Path.Combine(_root.FullName, "fake-muse");
        var config = _root.CreateSubdirectory("fixture-config");
        var auth = Path.Combine(config.CreateSubdirectory("muse").FullName, "auth.json");
        await File.WriteAllTextAsync(auth, """{"schema_version":1,"providers":{"meta":{"api_key":"fake-muse-key"}}}""");
        await File.WriteAllTextAsync(Path.Combine(_root.FullName, "native"), "saved-native");
        await ExecutableFixture.WriteAsync(script, """
            #!/usr/bin/env python3
            import json, sys, time
            from pathlib import Path
            def emit(obj):
                print(json.dumps({"jsonrpc": "2.0", **obj}), flush=True)
            def reply(id, result):
                emit({"id":id,"result":result})
            def error(id, kind=None):
                emit({"id":id,"error":{"code":-32020 if kind == "sessionNotFound" else -32001,
                    "message":"fixture failure","data":{"kind":kind}}})
            native = Path("native")
            scenario = Path("scenario")
            scenario = scenario.read_text() if scenario.is_file() else "ready"
            for raw in sys.stdin:
                msg = json.loads(raw)
                with Path("trace").open("a") as trace:
                    trace.write(json.dumps(msg) + "\n")
                method = msg["method"]; id = msg.get("id"); p = msg.get("params", {})
                if method == "initialize":
                    reply(id, {})
                elif method == "session/start":
                    sid = p["sessionId"]; native.write_text(sid)
                    reply(id, {"session":{"sessionId":sid,"modelId":p.get("modelId")}})
                elif method == "session/resume":
                    sid = p["sessionId"]
                    if scenario.startswith("missing") or sid != native.read_text():
                        kind = "notFound" if scenario == "missing-ambiguous" else "sessionNotFound" if scenario != "missing" else None
                        error(id, kind)
                    else:
                        data = {"session":{"sessionId":"another-id" if scenario == "foreign" else sid,"modelId":"muse-default"}}
                        if scenario == "busy":
                            data["session"]["activeTurnId"] = "older-turn"
                        if scenario == "projection":
                            data["history"] = {"noneReason":"projectionUnavailable"}
                        reply(id, data)
                elif method == "account/read":
                    reply(id, {"state":"accountLogin" if scenario == "missing-lane-mismatch" else "apiKey","credentialRequired":True})
                elif method == "session/setApprovalMode":
                    if scenario == "mode-denied":
                        error(id)
                    else:
                        reply(id, {})
                elif method == "session/setModel":
                    reply(id, {})
                elif method == "turn/start":
                    turn = p["commandId"]
                    body = {"sessionId":sid,"turnId":turn}
                    emit({"method":"item/completed","params":{**body,"item":{"turnId":turn,"itemId":"m1","kind":"agentMessage","text":"fixture response"}}})
                    reply(id, {"turnId":"unexpected" if scenario == "wrong-turn" else turn})
                    if scenario == "held":
                        time.sleep(60)
                    emit({"method":"turn/completed","params":{**body,"terminal":"completed"}})
                    break
            """);
        return new(script, [], new Dictionary<string, string> { ["XDG_CONFIG_HOME"] = config.FullName, ["MUSE_AUTH_PATH"] = "" });
    }

    private static async Task<IReadOnlyList<ProviderStreamEvent>> RunAsync(ProviderRouter router, ProviderTurnRequest request)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var frames = new List<ProviderStreamEvent>();
        await foreach (var frame in router.Resolve(ProviderDriverKind.Muse)!.ExecuteTurnAsync(request, deadline.Token))
            frames.Add(frame);
        return frames;
    }

    private JsonElement[] ReadTrace() =>
        File.ReadAllLines(Path.Combine(_root.FullName, "trace")).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();

    private static string Method(JsonElement frame) => frame.GetProperty("method").GetString()!;
    private static string[] PhaseNames(IReadOnlyList<ProviderStreamEvent> frames) =>
        frames.Where(f => f.Kind == ProviderStreamEventKind.StartupPhase).Select(f => f.Text).ToArray();

    public void Dispose() => _root.Delete(recursive: true);
}
