using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexLiveNativeSteerTests
{
    [Theory]
    [InlineData("accepted", NativeSteerOutcome.Acknowledged)]
    [InlineData("rejected", NativeSteerOutcome.Rejected)]
    [InlineData("ambiguous", NativeSteerOutcome.OutcomeUnknown)]
    [InlineData("accepted", NativeSteerOutcome.Acknowledged, true)]
    public async Task PinExpectedThreadAndTurnAndWriteOnlyOnce(string scenario, NativeSteerOutcome expected, bool standalone = false)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync(scenario);
        using var driver = new CodexCliDriver();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        ProviderNativeSteerRegistration? current = null;
        var request = fixture.Request(registration => current = registration);
        if (standalone) request = request with { Orchestrator = null };
        await using var events = driver.ExecuteTurnAsync(request, timeout.Token).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(ProviderStreamEventKind.StartupPhase, events.Current.Kind);
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(ProviderStreamEventKind.SessionIdentity, events.Current.Kind);
        var lease = Assert.IsType<ProviderNativeSteerRegistration>(current);
        Assert.Equal(request.NativeSteerRunId, lease.Identity.RunId);
        Assert.Equal("native-fixture", lease.Identity.ThreadId);
        Assert.Equal("turn-fixture", lease.Identity.NativeTurnId);
        var active = Admission(request, lease);

        const string draft = "Follow up, preserve \"quotes\"";
        // The event iterator remains suspended. Only the single stdout pump
        // can correlate the steer receipt to this independent write.
        Assert.Equal(expected, await lease.Lease.TrySendAsync(draft, true, () => active, timeout.Token));
        if (expected == NativeSteerOutcome.OutcomeUnknown)
            Assert.Equal(NativeSteerOutcome.Unavailable, await lease.Lease.TrySendAsync(draft, true, () => active, timeout.Token));

        Assert.True(await events.MoveNextAsync());
        Assert.Equal(ProviderStreamEventKind.Completed, events.Current.Kind);
        Assert.Null(current);
        Assert.False(await events.MoveNextAsync());

        var frames = fixture.Frames();
        Assert.Single(frames, item => Method(item) == "turn/start");
        var steer = Assert.Single(frames, item => Method(item) == "turn/steer").GetProperty("params");
        Assert.Equal("native-fixture", steer.GetProperty("threadId").GetString());
        Assert.Equal("turn-fixture", steer.GetProperty("expectedTurnId").GetString());
        Assert.Equal(draft, Assert.Single(steer.GetProperty("input").EnumerateArray()).GetProperty("text").GetString());
        if (expected == NativeSteerOutcome.OutcomeUnknown)
            Assert.DoesNotContain(frames, item => Method(item) == "thread/unsubscribe");
    }

    [Theory]
    [InlineData("tier-unsupported", NativeSteerOutcome.Acknowledged, true)]
    [InlineData("tier-applied", NativeSteerOutcome.Acknowledged, true)]
    [InlineData("tier-rejected", NativeSteerOutcome.Rejected, false)]
    [InlineData("tier-terminated", NativeSteerOutcome.OutcomeUnknown, false)]
    [InlineData("tier-foreign-only", NativeSteerOutcome.OutcomeUnknown, false)]
    public async Task ExplicitFastSteerUpdatesTheSameThreadAndOnlyFallsBackOnMethodNotFound(
        string scenario, NativeSteerOutcome outcome, bool sendsSteer)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync(scenario);
        using var driver = new CodexCliDriver();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        ProviderNativeSteerRegistration? current = null;
        var request = fixture.Request(registration => current = registration) with { Orchestrator = null };
        await using var events = driver.ExecuteTurnAsync(request, timeout.Token).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(ProviderStreamEventKind.StartupPhase, events.Current.Kind);
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(ProviderStreamEventKind.SessionIdentity, events.Current.Kind);
        var registration = Assert.IsType<ProviderNativeSteerRegistration>(current);
        var fast = Admission(request with { Selection = request.Selection with { ServiceTier = "fast" } }, registration);
        const string submittedMessageId = "message-steer-tier-attempt";
        // The test-only commit also builds before the application-ID seam exists.
        typeof(NativeSteerAdmission).GetProperty("ClientUserMessageId")?.SetValue(fast, submittedMessageId);
        Assert.Equal(NativeSteerOutcome.Unavailable, await registration.Lease.TrySendAsync("must not use a new model", true,
            () => fast with { RunningTurn = fast.RunningTurn with { Selection = fast.RunningTurn.Selection with { ModelId = "other" } } },
            timeout.Token));

        const string draft = "Hurry up.";
        Assert.Equal(outcome, await registration.Lease.TrySendAsync(draft, true, () => fast, timeout.Token));

        Assert.True(await events.MoveNextAsync());
        Assert.Equal(ProviderStreamEventKind.Completed, events.Current.Kind);
        Assert.False(await events.MoveNextAsync());
        var frames = fixture.Frames();
        Assert.Single(frames, frame => Method(frame) == "turn/start");
        var wire = frames.Where(frame => Method(frame) is "thread/settings/update" or "turn/steer").ToArray();
        Assert.Equal(sendsSteer ? new[] { "thread/settings/update", "turn/steer" } : new[] { "thread/settings/update" },
            wire.Select(Method));
        var settings = wire[0].GetProperty("params");
        Assert.Equal("native-fixture", settings.GetProperty("threadId").GetString());
        Assert.Equal("fast", settings.GetProperty("serviceTier").GetString());
        if (sendsSteer)
        {
            Assert.NotEqual(wire[0].GetProperty("id").GetInt32(), wire[1].GetProperty("id").GetInt32());
            var steer = wire[1].GetProperty("params");
            Assert.Equal("native-fixture", steer.GetProperty("threadId").GetString());
            Assert.Equal("turn-fixture", steer.GetProperty("expectedTurnId").GetString());
            Assert.Equal(submittedMessageId, steer.GetProperty("clientUserMessageId").GetString());
            Assert.Equal(draft, Assert.Single(steer.GetProperty("input").EnumerateArray()).GetProperty("text").GetString());
        }
    }

    [Fact]
    public async Task ProviderSideApprovalGuardBlocksEvenIfDesktopAdmissionIsStale()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync("approval");
        using var driver = new CodexCliDriver();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        ProviderNativeSteerRegistration? current = null;
        var request = fixture.Request(registration => current = registration);
        await using var events = driver.ExecuteTurnAsync(request, timeout.Token).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(ProviderStreamEventKind.StartupPhase, events.Current.Kind);
        Assert.True(await events.MoveNextAsync());
        var lease = Assert.IsType<ProviderNativeSteerRegistration>(current);
        Assert.True(await events.MoveNextAsync());
        var approval = Assert.IsType<ProviderApproval>(events.Current.Approval);
        Assert.Equal(ProviderStreamEventKind.ApprovalRequired, events.Current.Kind);
        Assert.Equal(NativeSteerOutcome.Rejected, await lease.Lease.TrySendAsync("do not transmit", true,
            () => Admission(request, lease), timeout.Token));
        Assert.True(approval.TryDecide(ProviderApprovalDecision.Deny));
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(ProviderStreamEventKind.ApprovalResolved, events.Current.Kind);
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(ProviderStreamEventKind.Completed, events.Current.Kind);
        Assert.False(await events.MoveNextAsync());
        Assert.Null(current);
        Assert.DoesNotContain(fixture.Frames(), frame => Method(frame) == "turn/steer");
    }

    [Fact]
    public async Task UnknownStableProtocolDoesNotRegisterAnActiveLease()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync("legacy");
        using var driver = new CodexCliDriver();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var calls = new List<ProviderNativeSteerRegistration?>();
        await foreach (var _ in driver.ExecuteTurnAsync(fixture.Request(calls.Add), timeout.Token)) { }
        Assert.Empty(calls);
        Assert.DoesNotContain(fixture.Frames(), frame => Method(frame) == "turn/steer");
    }

    private static NativeSteerAdmission Admission(ProviderTurnRequest request, ProviderNativeSteerRegistration lease) =>
        new(lease.Identity, new(request.Selection, request.RuntimeMode, request.InteractionMode), true, false, false, false);

    private static string? Method(JsonElement frame) => frame.TryGetProperty("method", out var method) ? method.GetString() : null;

    private sealed class Fixture(DirectoryInfo root, string path, string scenario) : IDisposable
    {
        public ProviderTurnRequest Request(Action<ProviderNativeSteerRegistration?> register) =>
            new(root.FullName, "first fixture prompt", new("fixture", ProviderDriverKind.Codex, "fixture-model", ""),
                RuntimeMode.ApprovalRequired, InteractionMode.Default,
                new(path, [], new Dictionary<string, string> { ["CODEX_HOME"] = root.FullName, ["STEER_CASE"] = scenario }),
                new(BinaryPath: path, HomePath: root.FullName),
                Orchestrator: new("/fixture/bridge", []), ConversationOwnerId: "application-owner",
                CodexThreadReuseScope: "known-scope", NativeSteerRunId: Guid.NewGuid(), RegisterNativeSteer: register);

        public JsonElement[] Frames() => File.ReadAllLines(Path.Combine(root.FullName, "frames")).Select(line =>
        {
            using var document = JsonDocument.Parse(line);
            return document.RootElement.Clone();
        }).ToArray();

        public static async Task<Fixture> CreateAsync(string scenario)
        {
            var root = Directory.CreateTempSubdirectory("libercode-native-steer-");
            try
            {
                var path = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "codex-fixture"), """
                    #!/bin/sh
                    complete() {
                      printf '%s\n' '{"method":"turn/completed","params":{"threadId":"native-fixture","turn":{"id":"turn-fixture","status":"completed"}}}'
                    }
                    while IFS= read -r line; do
                      printf '%s\n' "$line" >> "$CODEX_HOME/frames"
                      id=${line#*\"id\":}; id=${id%%,*}
                      case "$line" in
                        *'"method":"initialize"'*)
                          version=0.156.1
                          [ "$STEER_CASE" != legacy ] || version=0.155.0
                          printf '{"id":%s,"result":{"userAgent":"fixture/%s"}}\n' "$id" "$version" ;;
                        *'"method":"initialized"'*) ;;
                        *'"method":"thread/start"'*)
                          printf '{"id":%s,"result":{"thread":{"id":"native-fixture"}}}\n' "$id" ;;
                        *'"method":"turn/start"'*)
                          printf '{"id":%s,"result":{"turn":{"id":"turn-fixture"}}}\n' "$id"
                          if [ "$STEER_CASE" = approval ]; then
                            printf '%s\n' '{"id":70,"method":"item/commandExecution/requestApproval","params":{"threadId":"native-fixture","turnId":"turn-fixture","itemId":"item-1","command":"printf test"}}'
                          fi
                          if [ "$STEER_CASE" = legacy ]; then complete; fi ;;
                        *'"method":"thread/settings/update"'*)
                          case "$STEER_CASE" in
                            tier-unsupported)
                              printf '%s\n' '{"id":89,"result":{}}'
                              printf '{"id":%s,"error":{"code":-32601,"message":"Method not found"}}\n' "$id" ;;
                            tier-applied) printf '{"id":%s,"result":{}}\n' "$id" ;;
                            tier-foreign-only)
                              printf '%s\n' '{"id":89,"error":{"code":-32601,"message":"Method not found"}}'
                              # Continue reading stdin so an early steer cannot hide in the pipe.
                              ( sleep 0.4; complete ) & ;;
                            tier-rejected)
                              printf '{"id":%s,"error":{"code":-32602,"message":"Invalid settings"}}\n' "$id"
                              complete ;;
                            tier-terminated)
                              complete
                              printf '{"id":%s,"error":{"code":-32601,"message":"Method not found"}}\n' "$id" ;;
                            *) exit 12 ;;
                          esac ;;
                        *'"method":"turn/steer"'*)
                          case "$STEER_CASE" in
                            tier-unsupported|tier-applied)
                              printf '{"id":%s,"result":{"turnId":"turn-fixture"}}\n' "$id" ;;
                            accepted)
                              printf '%s\n' '{"id":89,"result":{"turnId":"foreign-turn"}}'
                              printf '{"id":%s,"result":{"turnId":"turn-fixture"}}\n' "$id" ;;
                            rejected) printf '{"id":%s,"error":{"code":-32602,"message":"fixtures reject"}}\n' "$id" ;;
                            ambiguous) printf '{"id":%s,"result":{"turnId":"foreign-turn"}}\n' "$id" ;;
                            *) exit 13 ;;
                          esac
                          complete ;;
                        *'"method":"thread/unsubscribe"'*)
                          printf '{"id":%s,"result":{"status":"unsubscribed"}}\n' "$id"
                          printf '%s\n' '{"method":"thread/closed","params":{"threadId":"native-fixture"}}' ;;
                        *'"id":70,'*) complete ;;
                        *) exit 12 ;;
                      esac
                    done
                    """);
                return new(root, path, scenario);
            }
            catch
            {
                root.Delete(recursive: true);
                throw;
            }
        }

        public void Dispose() => root.Delete(recursive: true);
    }
}
