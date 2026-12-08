using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PiNativeCompactTests
{
    private const string NativeId = "e5637585-4a24-4b3d-8a2a-f35d19db255d";
    private const string Scope = "fixture-pi-scope";
    private static readonly ModelSelection Selection = new("pi-fixture", ProviderDriverKind.Pi, "default", "");

    [Theory]
    [InlineData("/compact", true, null)]
    [InlineData("  /compact \r\n keep code\nand tests  ", true, "keep code\nand tests")]
    [InlineData("/compactness", false, null)]
    [InlineData("/compact/tmp", false, null)]
    [InlineData("please /compact", false, null)]
    [InlineData("/Compact", false, null)]
    public void ParsesOnlyExactLeadingNativeCommand(string text, bool expected, string? instructions)
    {
        Assert.Equal(expected, ProviderSetup.TryParsePiCompact(text, out var parsed));
        Assert.Equal(instructions, parsed);
    }

    [Fact]
    public async Task ReopensPersistedOwnerSessionAndSendsOnlyNativeCompactWithOptionalInstructions()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = await FakePi.CreateAsync();
        var db = Path.Combine(fixture.Root, "turns.db");
        string owner;
        using (var engine = new SqliteOrchestrationEngine(db))
        {
            owner = engine.CreateThread("project", "Project", "Original", Selection).ThreadId;
            var original = await RunAsync(fixture.Request(owner, "synthetic task"));
            Assert.Equal(ProviderStreamEventKind.Completed, original[^1].Kind);
            Assert.Equal(NativeId, Assert.Single(original, item => item.Kind == ProviderStreamEventKind.SessionIdentity).Text);
            engine.AppendTurn(owner, "synthetic task", "initial reply", Selection, execution:
                new(Selection, null, null, Scope, NativeId, NativeSessionConfirmed: true));
        }

        using var reopened = new SqliteOrchestrationEngine(db);
        var history = reopened.GetThread(owner)!.Turns;
        var plan = ProviderHandoffPlanner.Plan(history, Scope, ProviderHandoffPlanner.FindCheckpoint(history, Scope));
        Assert.Equal(NativeId, plan.NativeSessionId);
        Assert.Null(plan.Context);
        var compact = await RunAsync(fixture.Request(owner, "/compact \n keep context  ", plan.NativeSessionId, "compact"));
        Assert.Equal(ProviderStreamEventKind.Completed, compact[^1].Kind);
        Assert.Equal(NativeId, Assert.Single(compact, item => item.Kind == ProviderStreamEventKind.SessionIdentity).Text);
        Assert.Single(compact, item => item.Kind == ProviderStreamEventKind.ToolCallStarted);
        Assert.Single(compact, item => item.Kind == ProviderStreamEventKind.ToolCallCompleted && !item.ToolFailed);

        Assert.Equal(ProviderStreamEventKind.Completed,
            (await RunAsync(fixture.Request(owner, "/compact", NativeId, "compact")))[^1].Kind);
        Assert.Equal(ProviderStreamEventKind.Completed,
            (await RunAsync(fixture.Request(owner, "latest prompt only", NativeId)))[^1].Kind);
        var frames = fixture.Frames();
        Assert.Equal(["synthetic task", "latest prompt only"], frames.Where(f => Kind(f) == "prompt")
            .Select(f => f.GetProperty("message").GetString()));
        var compacts = frames.Where(f => Kind(f) == "compact").ToArray();
        Assert.Equal(2, compacts.Length);
        Assert.Equal("keep context", compacts[0].GetProperty("customInstructions").GetString());
        Assert.False(compacts[1].TryGetProperty("customInstructions", out _));
        Assert.Equal(4, fixture.Starts().Length);
        Assert.StartsWith("fresh ", fixture.Starts()[0]);
        Assert.All(fixture.Starts()[1..], start => Assert.Equal("resume " + fixture.Starts()[0]["fresh ".Length..], start));
    }

    [Fact]
    public async Task FreshForeignUndeclaredOrUnsupportedCompactNeverStartsNativeProcess()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = await FakePi.CreateAsync();
        await RunAsync(fixture.Request("owner-a", "seed"));
        var baseline = fixture.Frames().Length;
        var exact = fixture.Request("owner-a", "/compact", NativeId, "compact");
        var blocked = new[]
        {
            fixture.Request("owner-a", "/compact", command: "compact"),
            exact with { ConversationOwnerId = "other-conversation" },
            exact with { PiSessionScope = "different-account" },
            exact with { Command = null },
            exact with { TrailingCommandText = "could not be forwarded" },
            exact with { Attachments = [new("fake.txt", "text/plain", Path.Combine(fixture.Root, "fake.txt"))] },
            exact with { CommandArguments = new string('x', 16001) }
        };
        foreach (var request in blocked)
            Assert.Equal(ProviderStreamEventKind.Error, Assert.Single(await RunAsync(request)).Kind);
        Assert.Single(fixture.Starts());
        Assert.Equal(baseline, fixture.Frames().Length);
    }

    [Fact]
    public void NormalTurnsDetectScopeChangesOnlyForTheSameRegisteredPiInstance()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("project", "Project", "Owner", Selection);
        var anchored = engine.AppendTurn(thread.ThreadId, "stored prompt", "reply", Selection,
            execution: new(Selection, null, null, Scope, NativeId, NativeSessionConfirmed: true));
        Assert.True(ProviderSetup.HasPiScopeDrift([anchored], Selection, "new-profile-or-cwd"));
        Assert.True(ProviderSetup.HasPiScopeDrift([anchored], Selection, null));
        Assert.False(ProviderSetup.HasPiScopeDrift([anchored], Selection, Scope));
        Assert.False(ProviderSetup.HasPiScopeDrift([anchored], Selection with { InstanceId = "other-pi" }, "other"));
        Assert.False(ProviderSetup.HasPiScopeDrift([], Selection, "explicitly-fresh"));
    }

    [Fact]
    public async Task RejectsUnownedSessionHeaderAndSymlinkBeforeSpawning()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = await FakePi.CreateAsync();
        await RunAsync(fixture.Request("owner", "seed"));
        var file = fixture.Starts()[0]["fresh ".Length..];
        var original = await File.ReadAllTextAsync(file);
        await File.WriteAllTextAsync(file, original.Replace(fixture.Root, "/somewhere-else", StringComparison.Ordinal));
        var request = fixture.Request("owner", "/compact", NativeId, "compact");
        Assert.Equal(ProviderStreamEventKind.Error, Assert.Single(await RunAsync(request)).Kind);
        File.Move(file, Path.Combine(fixture.Root, "foreign.jsonl"));
        File.CreateSymbolicLink(file, Path.Combine(fixture.Root, "foreign.jsonl"));
        Assert.Equal(ProviderStreamEventKind.Error, Assert.Single(await RunAsync(request)).Kind);
        Assert.Single(fixture.Starts());
    }

    [Theory]
    [InlineData("wrong-start", false)]
    [InlineData("busy", false)]
    [InlineData("deny", true)]
    public async Task DenialIsNotSuccessAndTheSameExactSessionRemainsRetryable(string variant, bool sent)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = await FakePi.CreateAsync();
        await RunAsync(fixture.Request("owner", "seed"));
        var failed = await RunAsync(fixture.Request("owner", "/compact", NativeId, "compact", variant));
        Assert.Equal(ProviderStreamEventKind.Error, failed[^1].Kind);
        Assert.DoesNotContain(failed, item => item.Kind == ProviderStreamEventKind.Completed);
        Assert.DoesNotContain(failed, item => item.Text.Contains("raw-secret", StringComparison.Ordinal));
        Assert.Equal(sent ? 1 : 0, fixture.Frames().Count(frame => Kind(frame) == "compact"));

        var retry = await RunAsync(fixture.Request("owner", "/compact", NativeId, "compact"));
        Assert.Equal(ProviderStreamEventKind.Completed, retry[^1].Kind);
        Assert.Single(fixture.Frames(), frame => Kind(frame) == "prompt");
    }

    // T3 packages/provider-pi/src/server/adapter.test.ts:3768-3811 (15a3ce8).
    [Theory]
    [InlineData("t3-deny-before-start", "Nothing to compact (session too small)")]
    [InlineData("t3-deny-after-start", "model request failed")]
    public async Task T3PiCompactLifecycleFailuresRemainCorrelatedAndRedactRemoteText(string variant, string rawFailure)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = await FakePi.CreateAsync();
        var initial = await RunAsync(fixture.Request("owner", "seed"));
        Assert.Equal(ProviderStreamEventKind.Completed, initial[^1].Kind);
        var failed = await RunAsync(fixture.Request("owner", "/compact", NativeId, "compact", variant));
        var terminal = Assert.Single(failed, item => item.Kind == ProviderStreamEventKind.Error);
        Assert.Equal("Pi 未确认压缩上下文。未重新发送。", terminal.Text);
        Assert.Equal(terminal, failed[^1]);
        Assert.DoesNotContain(failed, item => item.Kind == ProviderStreamEventKind.Completed);
        Assert.DoesNotContain(failed, item => item.Text.Contains(rawFailure, StringComparison.Ordinal));
        var started = Assert.Single(failed, item => item.Kind == ProviderStreamEventKind.ToolCallStarted);
        var finished = Assert.Single(failed, item => item.Kind == ProviderStreamEventKind.ToolCallCompleted);
        Assert.True(finished.ToolFailed);
        Assert.False(string.IsNullOrEmpty(started.ActivityId));
        Assert.Equal(started.ActivityId, finished.ActivityId);
        Assert.Single(fixture.Frames(), item => Kind(item) == "compact");
        Assert.Single(fixture.Frames(), item => Kind(item) == "prompt");
        Assert.Equal(2, fixture.Starts().Length);
        Assert.Equal("resume " + fixture.Starts()[0]["fresh ".Length..], fixture.Starts()[1]);
    }

    [Fact]
    public async Task StopNeverRetriesOrFallsBackToPromptAndReleasesLease()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = await FakePi.CreateAsync();
        await RunAsync(fixture.Request("owner", "seed"));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var request = fixture.Request("owner", "/compact", NativeId, "compact", "stop");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            using var driver = (GenericCliStreamingDriver)new ProviderRouter().Resolve(ProviderDriverKind.Pi)!;
            await foreach (var item in driver.ExecuteTurnAsync(request, stop.Token))
                if (item.Kind == ProviderStreamEventKind.ToolCallStarted)
                {
                    using var receipt = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    while (!fixture.Frames().Any(f => Kind(f) == "compact")) await Task.Delay(10, receipt.Token);
                    Assert.Equal(ProviderStreamEventKind.Error,
                        Assert.Single(await RunAsync(fixture.Request("owner", "/compact", NativeId, "compact"))).Kind);
                    stop.Cancel();
                }
        });
        var frames = fixture.Frames();
        Assert.Single(frames, f => Kind(f) == "compact");
        Assert.Single(frames, f => Kind(f) == "prompt");
        Assert.InRange(frames.Count(f => Kind(f) == "abort"), 0, 1);
        Assert.Equal(2, fixture.Starts().Length);
        Assert.Equal(ProviderStreamEventKind.Completed,
            (await RunAsync(fixture.Request("owner", "/compact", NativeId, "compact")))[^1].Kind);
    }

    [Theory]
    [InlineData("active-success", NativeSteerOutcome.Acknowledged)]
    [InlineData("active-deny", NativeSteerOutcome.Rejected)]
    public async Task ActiveCompactStaysOnOriginalProcessAndWaitsForCorrelatedReceipt(string variant, NativeSteerOutcome expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = await FakePi.CreateAsync();
        await RunAsync(fixture.Request("owner", "seed"));
        using var time = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var driver = (GenericCliStreamingDriver)new ProviderRouter().Resolve(ProviderDriverKind.Pi)!;
        var received = new TaskCompletionSource<ProviderNativeSteerRegistration>(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = Guid.NewGuid();
        var request = fixture.Request("owner", "active original prompt", NativeId, variant: variant) with
        {
            NativeSteerRunId = run,
            RegisterNativeSteer = ready => { if (ready is not null) received.TrySetResult(ready); }
        };
        var streaming = CollectActiveAsync(driver, request, time.Token);
        var registration = await received.Task.WaitAsync(time.Token);
        Assert.Equal(run, registration.Identity.RunId);
        Assert.Equal(NativeId, registration.Identity.ThreadId);
        Assert.Equal(Scope, registration.PiCompactScope);
        NativeSteerAdmission Admission() => new(registration.Identity, new(Selection, RuntimeMode.FullAccess, InteractionMode.Default),
            true, false, false, false);
        Assert.Equal(NativeSteerOutcome.Rejected,
            await registration.Lease.TrySendAsync("not a Pi compact command", true, Admission, time.Token));
        var outcome = await registration.Lease.TrySendAsync("/compact keep tests", true, Admission, time.Token);
        Assert.Equal(expected, outcome);
        var events = await streaming.WaitAsync(time.Token);
        Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
        Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.TextDelta && evt.Text == "before compact");
        Assert.Equal(expected == NativeSteerOutcome.Rejected,
            Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.ToolCallCompleted).ToolFailed);
        Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.ToolCallStarted);

        var frames = fixture.Frames();
        Assert.Equal(2, fixture.Starts().Length);
        Assert.Equal(2, frames.Count(f => Kind(f) == "prompt"));
        var wire = Assert.Single(frames, f => Kind(f) == "compact");
        Assert.Equal("keep tests", wire.GetProperty("customInstructions").GetString());
        Assert.DoesNotContain(frames, f => Kind(f) == "abort");
    }

    [Fact]
    public async Task ActiveCompactStopRetiresOutstandingReceiptAndDoesNotRepeatAction()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = await FakePi.CreateAsync();
        await RunAsync(fixture.Request("owner", "seed"));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var driver = (GenericCliStreamingDriver)new ProviderRouter().Resolve(ProviderDriverKind.Pi)!;
        var ready = new TaskCompletionSource<ProviderNativeSteerRegistration>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = fixture.Request("owner", "active original prompt", NativeId, variant: "active-stop") with
        {
            NativeSteerRunId = Guid.NewGuid(),
            RegisterNativeSteer = registration => { if (registration is not null) ready.TrySetResult(registration); }
        };
        var run = CollectActiveAsync(driver, request, stop.Token, item =>
        {
            if (item.Kind == ProviderStreamEventKind.ToolCallStarted) started.TrySetResult();
        });
        var registration = await ready.Task.WaitAsync(stop.Token);
        NativeSteerAdmission Admission() => new(registration.Identity, new(Selection, RuntimeMode.FullAccess, InteractionMode.Default),
            true, false, false, false);
        var sending = registration.Lease.TrySendAsync("/compact", true, Admission, stop.Token).AsTask();
        await started.Task.WaitAsync(stop.Token);
        stop.Cancel();
        Assert.Equal(NativeSteerOutcome.OutcomeUnknown, await sending);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await run);
        Assert.Single(fixture.Frames(), frame => Kind(frame) == "compact");
        Assert.Equal(2, fixture.Frames().Count(frame => Kind(frame) == "prompt"));
        Assert.Equal(ProviderStreamEventKind.Completed,
            (await RunAsync(fixture.Request("owner", "continue explicitly", NativeId)))[^1].Kind);
    }

    [Fact]
    public async Task FreshFirstTurnDoesNotAdvertiseTheActiveCompactLease()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = await FakePi.CreateAsync();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var driver = (GenericCliStreamingDriver)new ProviderRouter().Resolve(ProviderDriverKind.Pi)!;
        var advertised = false;
        var receivedFirstDelta = false;
        var request = fixture.Request("owner", "fresh first prompt", variant: "active-first") with
        {
            NativeSteerRunId = Guid.NewGuid(),
            RegisterNativeSteer = registration => advertised |= registration is not null
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await CollectActiveAsync(driver, request, stop.Token, item =>
            {
                if (item.Kind != ProviderStreamEventKind.TextDelta) return;
                receivedFirstDelta = true;
                stop.Cancel();
            });
        });
        Assert.True(receivedFirstDelta);
        Assert.False(advertised);
        Assert.StartsWith("fresh ", Assert.Single(fixture.Starts()));
        Assert.DoesNotContain(fixture.Frames(), frame => Kind(frame) == "compact");
    }

    [Fact]
    public async Task ActiveCompactRejectsProviderFileDriftBeforeSendingMutation()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = await FakePi.CreateAsync();
        await RunAsync(fixture.Request("owner", "seed"));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var driver = (GenericCliStreamingDriver)new ProviderRouter().Resolve(ProviderDriverKind.Pi)!;
        var ready = new TaskCompletionSource<ProviderNativeSteerRegistration>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = fixture.Request("owner", "active original prompt", NativeId, variant: "active-drift") with
        {
            NativeSteerRunId = Guid.NewGuid(),
            RegisterNativeSteer = registration => { if (registration is not null) ready.TrySetResult(registration); }
        };
        var run = CollectActiveAsync(driver, request, stop.Token);
        var registration = await ready.Task.WaitAsync(stop.Token);
        NativeSteerAdmission Admission() => new(registration.Identity, new(Selection, RuntimeMode.FullAccess, InteractionMode.Default),
            true, false, false, false);
        Assert.Equal(NativeSteerOutcome.Rejected, await registration.Lease.TrySendAsync("/compact", true, Admission, stop.Token));
        Assert.DoesNotContain(fixture.Frames(), frame => Kind(frame) == "compact");
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await run);
    }

    private static async Task<List<ProviderStreamEvent>> CollectActiveAsync(GenericCliStreamingDriver driver,
        ProviderTurnRequest request, CancellationToken ct, Action<ProviderStreamEvent>? observe = null)
    {
        var events = new List<ProviderStreamEvent>();
        await foreach (var item in driver.ExecuteTurnAsync(request, ct))
        {
            events.Add(item);
            observe?.Invoke(item);
        }
        return events;
    }

    private static async Task<List<ProviderStreamEvent>> RunAsync(ProviderTurnRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var driver = (GenericCliStreamingDriver)new ProviderRouter().Resolve(ProviderDriverKind.Pi)!;
        var events = new List<ProviderStreamEvent>();
        await foreach (var item in driver.ExecuteTurnAsync(request, timeout.Token)) events.Add(item);
        return events;
    }

    private static string? Kind(JsonElement frame) => frame.GetProperty("type").GetString();

    private sealed class FakePi(DirectoryInfo root, string cli) : IDisposable
    {
        public string Root => root.FullName;
        public string[] Starts() => File.ReadAllLines(Path.Combine(Root, "starts"));
        public JsonElement[] Frames() => File.ReadAllLines(Path.Combine(Root, "frames")).Select(line =>
        {
            using var document = JsonDocument.Parse(line);
            return document.RootElement.Clone();
        }).ToArray();

        public ProviderTurnRequest Request(string owner, string prompt, string? resume = null, string? command = null, string variant = "") =>
            new(Root, prompt, Selection, RuntimeMode.FullAccess, InteractionMode.Default,
                new ProviderLaunch(cli, ["--session-dir", "/must-not-use"], new Dictionary<string, string> { ["PI_CASE"] = variant }),
                SessionDirectory: Path.Combine(Root, "managed"), Command: command, ResumeSessionId: resume,
                ConversationOwnerId: owner, RequireExactResume: command == "compact", PiSessionScope: Scope);

        public static async Task<FakePi> CreateAsync()
        {
            var dir = Directory.CreateTempSubdirectory("libercode-pi-compact-");
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(dir.FullName, "pi"), """
                #!/bin/sh
                [ "$1" = --mode ] && [ "$2" = rpc ] && [ "$3" = --session-dir ] || exit 5
                bucket=$4
                native=e5637585-4a24-4b3d-8a2a-f35d19db255d
                file="$bucket/2026-12-08T12-00-00.000Z_$native.jsonl"
                [ "$bucket" != /must-not-use ] || exit 6
                if [ "$5" = --session ]; then
                  [ "$6" = "$file" ] && [ -f "$file" ] || exit 7
                  printf 'resume %s\n' "$file" >> starts
                  count=2
                else
                  [ ! -e "$file" ] || exit 8
                  printf 'fresh %s\n' "$file" >> starts
                  count=0
                fi
                streaming=false
                while IFS= read -r line; do
                  printf '%s\n' "$line" >> frames
                  id=${line#*\"id\":}; id=${id%%,*}
                  case "$line" in
                    *'"type":"get_state"'*)
                      actual=$native
                      busy=false
                      [ "$PI_CASE" != wrong-start ] || actual=aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee
                      [ "$PI_CASE" != active-drift ] || [ "$streaming" != true ] || actual=aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee
                      [ "$PI_CASE" != busy ] || busy=true
                      printf '{"id":%s,"type":"response","command":"get_state","success":true,"data":{"sessionId":"%s","sessionFile":"%s","messageCount":%s,"isStreaming":%s,"isCompacting":%s}}\n' "$id" "$actual" "$file" "$count" "$streaming" "$busy"
                      ;;
                    *'"type":"prompt"'*)
                      if [ "$count" = 0 ]; then
                        printf '{"type":"session","id":"%s","cwd":"%s"}\n' "$native" "$PWD" > "$file"
                        count=2
                      fi
                      case "$PI_CASE" in
                        active-*) streaming=true; printf '%s\n' '{"id":"prompt","type":"response","command":"prompt","success":true}' '{"type":"message_update","assistantMessageEvent":{"type":"text_delta","delta":"before compact"}}' ;;
                        *) printf '%s\n' '{"type":"agent_end"}' ;;
                      esac
                      ;;
                    *'"type":"compact"'*)
                      streaming=false
                      [ "$count" = 2 ] || exit 9
                      printf '%s\n' '{"type":"agent_end"}' '{"id":"wrong","type":"response","command":"compact","success":true,"data":{"summary":"wrong","firstKeptEntryId":"no"}}'
                      case "$PI_CASE" in active-*) printf '%s\n' '{"type":"compaction_start"}' ;; esac
                      case "$PI_CASE" in
                        t3-deny-before-start) printf '{"id":%s,"type":"response","command":"compact","success":false,"error":"Nothing to compact (session too small)"}\n' "$id" ;;
                        t3-deny-after-start)
                          printf '%s\n' '{"type":"compaction_start","reason":"manual"}' '{"type":"compaction_end","reason":"manual","result":null,"aborted":false,"errorMessage":"Compaction failed: model request failed"}'
                          printf '{"id":%s,"type":"response","command":"compact","success":false,"error":"model request failed"}\n' "$id" ;;
                        stop|active-stop) ;;
                        deny|active-deny) printf '{"id":%s,"type":"response","command":"compact","success":false,"error":"raw-secret"}\n' "$id" ;;
                        *) printf '{"id":%s,"type":"response","command":"compact","success":true,"data":{"summary":"fixture","firstKeptEntryId":"kept"}}\n' "$id" ;;
                      esac
                      ;;
                    *'"type":"abort"'*) exit 0 ;;
                    *) exit 10 ;;
                  esac
                done
                """);
            return new(dir, cli);
        }

        public void Dispose() => root.Delete(recursive: true);
    }
}
