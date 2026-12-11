using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeNativeSteerDeliveryTests : IDisposable
{
    private const string Session = "736d57b8-6a70-40e2-a0c1-44366c18414c";
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("libercode-claude-live-steer-");

    [Theory]
    [InlineData("inline", NativeSteerOutcome.AcceptedInSession)]
    [InlineData("new-segment", NativeSteerOutcome.AcceptedInSession)]
    [InlineData("rejected", NativeSteerOutcome.Rejected)]
    [InlineData("unverified", NativeSteerOutcome.OutcomeUnknown)]
    [InlineData("meter-complete", NativeSteerOutcome.AcceptedInSession)]
    [InlineData("meter-no-final", NativeSteerOutcome.AcceptedInSession)]
    [InlineData("meter-error", NativeSteerOutcome.AcceptedInSession)]
    [InlineData("meter-interrupted", NativeSteerOutcome.AcceptedInSession)]
    [InlineData("stop-unread", NativeSteerOutcome.OutcomeUnknown)]
    [InlineData("stop-read", NativeSteerOutcome.AcceptedInSession)]
    [InlineData("stop-ended-task", NativeSteerOutcome.OutcomeUnknown)]
    [InlineData("meter-unattributed", NativeSteerOutcome.AcceptedInSession)]
    [InlineData("known-skill-boundary", NativeSteerOutcome.AcceptedInSession)]
    public async Task UsesNextPriorityAndOnlyAcknowledgesAnExactRootSdkReceipt(string scenario, NativeSteerOutcome expected)
    {
        if (OperatingSystem.IsWindows()) return;
        var home = Path.Combine(_temp.FullName, "claude-home");
        Directory.CreateDirectory(home);
        if (scenario == "known-skill-boundary")
        {
            var settings = Path.Combine(home, "settings.json");
            await File.WriteAllTextAsync(settings, """{"permissions":{"defaultMode":"default"}}""");
            var folder = Path.Combine(home, "skills", "full-send");
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "SKILL.md"), "---\nname: full-send\n---\nAn inert fixture; do not run.\n");
        }
        var executable = await ExecutableFixture.WriteAsync(Path.Combine(_temp.FullName, "claude"), """
            #!/usr/bin/env python3
            import json
            import os
            import pathlib
            import sys

            def emit(**value):
                print(json.dumps(value), flush=True)

            def read():
                return json.loads(sys.stdin.readline())

            session = "736d57b8-6a70-40e2-a0c1-44366c18414c"
            mode = os.environ["STEER_FIXTURE_MODE"]
            assert pathlib.Path(os.environ["CLAUDE_CONFIG_DIR"]) == pathlib.Path.cwd() / "claude-home"
            pathlib.Path("launch-args").write_text(json.dumps(sys.argv[1:]))
            assert "--replay-user-messages" in sys.argv
            init = read()
            assert init["request"]["subtype"] == "initialize"
            emit(type="system", subtype="init", session_id=session)
            emit(type="control_response", response={"subtype":"success", "request_id":init["request_id"], "response":{}})
            first = read()
            pathlib.Path("initial-wire").write_text(json.dumps(first))
            first_id = first["uuid"]
            emit(type="command_lifecycle", command_uuid=first_id, state="started", session_id=session)
            if mode.startswith("stop-"):
                emit(type="assistant", session_id=session, parent_tool_use_id=None,
                     user_message_uuids=[first_id], message={"content":[
                        {"type":"tool_use","id":"fixture-foreground","name":"Bash",
                         "input":{"command":"INERT FIXTURE - NEVER EXECUTED"}}]})
                emit(type="system", subtype="task_started", session_id=session,
                     parent_tool_use_id=None, task_type="local_bash", is_backgrounded=False,
                     task_id="fixture-task", tool_use_id="fixture-foreground")
            emit(type="stream_event", session_id=session, user_message_uuid=first_id, event={"delta":{"text":"original output"}})
            second = read()
            if mode == "known-skill-boundary":
                assert second["message"]["content"] == "also check $HOME/cache and $unknown-skill"
            pathlib.Path("wire").write_text(json.dumps([first, second]))
            steer_id = second["uuid"]
            if not mode.startswith("stop-"):
                emit(type="command_lifecycle", command_uuid=steer_id, state="queued", session_id=session)
            emit(type="command_lifecycle", command_uuid=steer_id, state="started", session_id=session, parent_tool_use_id="not-the-root")
            emit(type="command_lifecycle", command_uuid=first_id, state="started", session_id=session)
            if mode.startswith("stop-"):
                emit(type="assistant", session_id=session, parent_tool_use_id="fixture-foreign-child",
                     user_message_uuids=[steer_id], message={"content":[{"type":"text","text":"child echo"}]})
                if mode == "stop-read":
                    emit(type="assistant", session_id=session, parent_tool_use_id=None,
                         user_message_uuids=[steer_id],
                         message={"content":[{"type":"text","text":"owned Guide read barrier"}]})
                if mode == "stop-ended-task":
                    emit(type="system", subtype="task_notification", session_id=session,
                         task_id="fixture-task", status="completed")
                emit(type="stream_event", session_id=session, user_message_uuid=first_id,
                     event={"delta":{"text":"Stop evidence barrier"}})
                interrupt = read()
                assert interrupt["request"]["subtype"] == "interrupt"
                emit(type="control_response", response={"subtype":"success",
                     "request_id":interrupt["request_id"],"response":{}})
                sys.exit(0)
            if mode == "unverified":
                sys.exit(0)
            if mode == "rejected":
                emit(type="command_lifecycle", command_uuid=steer_id, state="refused", session_id=session)
                emit(type="result", session_id=session, user_message_uuid=first_id, result="original complete", is_error=False)
            elif mode.startswith("meter-"):
                emit(type="result", session_id=session, user_message_uuid="another-root-job", subtype="success",
                    result="foreign result", usage={"input_tokens":9900,"output_tokens":9900})
                if mode == "meter-unattributed":
                    emit(type="result", session_id=session, subtype="success", result="unattributed",
                        usage={"input_tokens":9900,"output_tokens":9900})
                else:
                    emit(type="result", session_id=session, user_message_uuid=first_id, subtype="success",
                        result="original native result", usage={"input_tokens":4,"output_tokens":2})
                emit(type="command_lifecycle", command_uuid=steer_id, state="started", session_id=session)
                emit(type="assistant", session_id=session, user_message_uuid=steer_id, message={"content":[{"type":"text","text":"new native segment"}]})
                if mode == "meter-interrupted":
                    sys.exit(0)
                elif mode == "meter-error":
                    emit(type="result", session_id=session, user_message_uuid=steer_id, subtype="error_during_execution",
                        result="guided failure", is_error=True)
                elif mode in ("meter-complete", "meter-unattributed"):
                    emit(type="result", session_id=session, user_message_uuid=steer_id, subtype="success",
                        result="guided complete", usage={"input_tokens":5,"output_tokens":3})
                else:
                    emit(type="result", session_id=session, user_message_uuid=steer_id, subtype="success",
                        result="guided complete")
            elif mode == "new-segment":
                emit(type="result", session_id=session, user_message_uuid="another-root-job", result="foreign result", is_error=False)
                emit(type="result", session_id=session, user_message_uuid=first_id, result="original native result", is_error=False)
                emit(type="command_lifecycle", command_uuid=steer_id, state="started", session_id=session)
                emit(type="assistant", session_id=session, user_message_uuid=steer_id, message={"content":[{"type":"text","text":"new native segment"}]})
                emit(type="result", session_id=session, user_message_uuid=steer_id, result="guided complete", is_error=False)
            else:
                emit(type="command_lifecycle", command_uuid=steer_id, state="started", session_id=session)
                emit(type="result", session_id=session, user_message_uuids=[first_id, steer_id], result="guided complete", is_error=False)
            for line in sys.stdin:
                raise RuntimeError("no more than one steer permitted by the fixture")
            """);
        using var router = new ProviderRouter();
        var driver = Assert.IsType<ClaudeCliDriver>(router.Resolve(ProviderDriverKind.Claude));
        var seen = new TaskCompletionSource<ProviderNativeSteerRegistration>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readyForGuide = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runId = Guid.NewGuid();
        var selection = new ModelSelection("fixture", ProviderDriverKind.Claude, "test", "");
        var launch = new ProviderLaunch(executable, [], new Dictionary<string, string> { ["STEER_FIXTURE_MODE"] = scenario, ["CLAUDE_CONFIG_DIR"] = home });
        var request = new ProviderTurnRequest(_temp.FullName, "original user prompt", selection,
            RuntimeMode.ApprovalRequired, InteractionMode.Default, launch, ConversationOwnerId: "local-thread",
            NativeSteerRunId: runId, RegisterNativeSteer: registration => { if (registration is not null) seen.TrySetResult(registration); });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var userStop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var stopBarrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new List<ProviderStreamEvent>();
        var completion = ExecutableFixture.RunAsync(async () =>
        {
            await foreach (var item in driver.ExecuteTurnAsync(request, userStop.Token))
            {
                events.Add(item);
                if (item.Kind == ProviderStreamEventKind.TextDelta && item.Text == "Stop evidence barrier") stopBarrier.TrySetResult();
                if (item.Kind == ProviderStreamEventKind.TextDelta && item.Text == "original output") readyForGuide.TrySetResult();
            }
        });
        var started = await Task.WhenAny(readyForGuide.Task, completion).WaitAsync(deadline.Token);
        if (started == completion)
        {
            await completion;
            var details = string.Join(" | ", events.Select(item => item.Kind + ": " + item.Text));
            var argvFile = Path.Combine(_temp.FullName, "launch-args");
            var argv = File.Exists(argvFile) ? await File.ReadAllTextAsync(argvFile) : "(no process trace)";
            Assert.Fail("Provider completed before the original response: " + details + " argv=" + argv);
        }
        var registration = await seen.Task.WaitAsync(deadline.Token);
        Assert.Equal(Session, registration.Identity.ThreadId);
        Assert.Equal(runId, registration.Identity.RunId);
        var admission = new NativeSteerAdmission(registration.Identity, new(selection, request.RuntimeMode, request.InteractionMode),
            true, false, false, false);
        var guide = "guide the ongoing query";
        if (scenario == "known-skill-boundary")
        {
            const string known = "then fix it with $full-send . Ask it";
            guide = "also check $HOME/cache and $unknown-skill";
            Assert.True(registration.ClaudeNeedsOwnTurn?.Invoke(known) == true,
                "the exact running Claude owner must recognize its installed full-send reference");
            Assert.False(registration.ClaudeNeedsOwnTurn!.Invoke(guide));
            Assert.False(registration.ClaudeNeedsOwnTurn.Invoke("$full-send."));
            Assert.False(registration.ClaudeNeedsOwnTurn.Invoke("$full-send:other"));
            Assert.False(registration.ClaudeNeedsOwnTurn.Invoke("$FULL-SEND"));
            Assert.True(registration.ClaudeNeedsOwnTurn.Invoke("please use €full-send"));
            var added = Path.Combine(home, "skills", "added-during-guide");
            Directory.CreateDirectory(added);
            await File.WriteAllTextAsync(Path.Combine(added, "SKILL.md"), "---\nname: added-during-guide\n---\nInert.\n", deadline.Token);
            Assert.False(registration.ClaudeNeedsOwnTurn.Invoke("$added-during-guide"));
            Assert.Equal(NativeSteerOutcome.Rejected,
                await registration.Lease.TrySendAsync("$added-during-guide", true, () => admission, deadline.Token));
            Assert.Equal(NativeSteerOutcome.Rejected,
                await registration.Lease.TrySendAsync(known, true, () => admission, deadline.Token));
            var settings = Path.Combine(home, "settings.json");
            await File.WriteAllTextAsync(settings, """{"skillOverrides":{"full-send":false}}""", deadline.Token);
            Assert.Equal(NativeSteerOutcome.Rejected,
                await registration.Lease.TrySendAsync("keep $unclassified-skill", true, () => admission, deadline.Token));
            await File.WriteAllTextAsync(settings, """{"permissions":{"defaultMode":"default"}}""", deadline.Token);
            Assert.False(File.Exists(Path.Combine(_temp.FullName, "wire")));
            Assert.True(registration.Lease.IsAvailable);
        }
        if (scenario.StartsWith("stop-", StringComparison.Ordinal))
        {
            var send = registration.Lease.TrySendAsync(guide, true, () => admission, userStop.Token).AsTask();
            try
            {
                await stopBarrier.Task.WaitAsync(deadline.Token);
                using var wire = JsonDocument.Parse(await File.ReadAllTextAsync(
                    Path.Combine(_temp.FullName, "wire"), deadline.Token));
                var messages = wire.RootElement.EnumerateArray().ToArray();
                Assert.Equal(2, messages.Length);
                Assert.Equal("next", messages[1].GetProperty("priority").GetString());
                Assert.Equal(guide, messages[1].GetProperty("message").GetProperty("content").GetString());
                Assert.NotEqual(messages[0].GetProperty("uuid").GetString(), messages[1].GetProperty("uuid").GetString());
                var take = (Func<string?>?)registration.GetType().GetProperty(
                    "TakeClaudeUnreadGuideOnExplicitStop")?.GetValue(registration);
                if (take is not null && scenario == "stop-unread")
                {
                    // The process can send its stdout barrier before our asynchronous stdin
                    // flush continuation has published the completed write.
                    string? observed = null;
                    for (var attempt = 0; observed is null && attempt < 40; attempt++)
                    {
                        observed = take();
                        if (observed is null) await Task.Delay(5, deadline.Token);
                    }
                    Assert.Equal(guide, observed);
                }
                else
                {
                    if (scenario == "stop-read") Assert.Equal(expected, await send.WaitAsync(deadline.Token));
                    Assert.Equal(scenario == "stop-unread" ? guide : null, take?.Invoke());
                }
                Assert.Null(take?.Invoke());
            }
            finally
            {
                await userStop.CancelAsync();
                try { await completion.WaitAsync(deadline.Token); }
                catch (OperationCanceledException) when (userStop.IsCancellationRequested && !deadline.IsCancellationRequested) { }
                try { await send.WaitAsync(deadline.Token); }
                catch (OperationCanceledException) when (userStop.IsCancellationRequested && !deadline.IsCancellationRequested) { }
            }
            return;
        }
        var result = await registration.Lease.TrySendAsync(guide, true, () => admission, deadline.Token);
        Assert.Equal(expected, result);
        await completion.WaitAsync(deadline.Token);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_temp.FullName, "wire"), deadline.Token));
        var sent = doc.RootElement.EnumerateArray().ToArray();
        Assert.Equal(2, sent.Length);
        Assert.Equal(registration.Identity.NativeTurnId, sent[0].GetProperty("uuid").GetString());
        Assert.NotEqual(registration.Identity.NativeTurnId, sent[1].GetProperty("uuid").GetString());
        Assert.Equal("next", sent[1].GetProperty("priority").GetString());
        Assert.Equal(Session, sent[1].GetProperty("session_id").GetString());
        Assert.Equal(guide, sent[1].GetProperty("message").GetProperty("content").GetString());
        if (scenario.StartsWith("meter-"))
        {
            var terminal = Assert.Single(events, item => item.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error);
            Assert.Equal(scenario is "meter-error" or "meter-interrupted" ? ProviderStreamEventKind.Error : ProviderStreamEventKind.Completed,
                terminal.Kind);
            Assert.Equal(scenario == "meter-complete"
                    ? new ClaudeTurnUsage(ClaudeUsageStatus.Complete, false, 9, OutputTokens: 5)
                    : scenario == "meter-unattributed"
                        ? new ClaudeTurnUsage(ClaudeUsageStatus.Partial, false, 5, OutputTokens: 3)
                        : new ClaudeTurnUsage(ClaudeUsageStatus.Partial, false, 4, OutputTokens: 2),
                terminal.ClaudeUsage);
            var measuredPart = Assert.Single(events, item => item.Kind == ProviderStreamEventKind.PermissionNotice &&
                item.Text.Contains("下一段"));
            Assert.Equal(scenario == "meter-unattributed" ? null : new ClaudeTurnUsage(ClaudeUsageStatus.Partial, false, 4, OutputTokens: 2),
                measuredPart.ClaudeUsage);

            var database = Path.Combine(_temp.FullName, "meter.sqlite");
            string threadId;
            using (var store = new SqliteOrchestrationEngine(database))
            {
                threadId = store.CreateThread("project", _temp.FullName, "steer", selection).ThreadId;
                store.AppendTurn(threadId, "original user prompt", "offline result", selection,
                    execution: new(selection, null, null, ClaudeUsage: terminal.ClaudeUsage));
            }
            using var reopened = new SqliteOrchestrationEngine(database);
            Assert.Equal(terminal.ClaudeUsage, Assert.Single(reopened.GetThread(threadId)!.Turns).Execution!.ClaudeUsage);
            return;
        }

        if (scenario == "unverified")
            Assert.DoesNotContain(events, item => item.Kind == ProviderStreamEventKind.Completed);
        else
            Assert.Equal(scenario == "rejected" ? "original complete" : "guided complete",
                Assert.Single(events, item => item.Kind == ProviderStreamEventKind.Completed).Text);
        if (expected == NativeSteerOutcome.AcceptedInSession)
            Assert.Equal(scenario == "new-segment" ? "new native segment" : "guided complete",
                Assert.Single(events, item => item.Kind == ProviderStreamEventKind.TextDelta && item.StartsMessage).Text);
        Assert.Equal(scenario == "new-segment", events.Any(item =>
            item.Kind == ProviderStreamEventKind.PermissionNotice && item.Text.Contains("下一段")));
    }

    [Theory]
    [InlineData("accepted", NativeSteerOutcome.AcceptedInSession)]
    [InlineData("rejected", NativeSteerOutcome.OutcomeUnknown)]
    public async Task SwitchesSameLiveClaudeQueryBeforeOfferingOneGuide(string mode, NativeSteerOutcome expected)
    {
        if (OperatingSystem.IsWindows()) return;
        var executable = await ExecutableFixture.WriteAsync(Path.Combine(_temp.FullName, "claude"), """
            #!/usr/bin/env python3
            import json
            import os
            import pathlib
            import select
            import sys
            import time
            def emit(**frame):
                print(json.dumps(frame), flush=True)
            def read():
                data = bytearray()
                for _ in range(8192):
                    c = os.read(0, 1)
                    if not c:
                        raise RuntimeError('fixture input ended unexpectedly')
                    if c == b'\n':
                        frame = json.loads(data)
                        with open('model-wire.ndjson', 'a') as out:
                            out.write(json.dumps(frame) + '\n')
                        return frame
                    data.extend(c)
                raise RuntimeError('fixture input exceeded limit')
            def no_input():
                assert not select.select([0], [], [], 0.15)[0], 'unacknowledged or rejected control let a frame through'
            def ack(key, subtype='success'):
                emit(type='control_response', response={'subtype': subtype, 'request_id': key, 'response': {}})
            def wait_for(marker):
                for _ in range(250):
                    if pathlib.Path(marker).exists(): return
                    time.sleep(0.02)
                raise RuntimeError('fixture barrier not released: ' + marker)
            session = '736d57b8-6a70-40e2-a0c1-44366c18414c'
            mode = os.environ['STEER_FIXTURE_MODE']
            assert '--replay-user-messages' in sys.argv
            assert sys.argv[sys.argv.index('--model') + 1] == 'claude-opus-5-5'
            init = read(); assert init['request']['subtype'] == 'initialize'
            emit(type='system', subtype='init', session_id=session)
            ack(init['request_id'])
            first = read(); assert first['type'] == 'user'
            original = first['uuid']
            emit(type='command_lifecycle', session_id=session, command_uuid=original, state='started')
            emit(type='stream_event', session_id=session, user_message_uuid=original, event={'delta':{'text':'Opus is running'}})
            switch = read(); assert switch['request']['subtype'] == 'set_model'
            assert switch['request']['model'] == 'claude-sonnet-4-6'
            ack('foreign-model-ack')
            no_input()
            ack(switch['request_id'])
            flags = read(); assert flags['request']['subtype'] == 'apply_flag_settings'
            assert flags['request_id'] != switch['request_id']
            assert flags['request']['settings'] == {'effortLevel':'high', 'fastMode':None, 'ultracode':None}
            ack(switch['request_id'])
            no_input()
            ack(flags['request_id'], 'error' if mode == 'rejected' else 'success')
            if mode == 'rejected':
                wait_for('guide-settled')
                no_input()
                emit(type='result', session_id=session, user_message_uuid=original,
                    subtype='success', result='original complete', is_error=False)
            else:
                guide = read()
                assert guide['type'] == 'user' and guide['priority'] == 'next' and guide['session_id'] == session
                assert guide['uuid'] != original
                emit(type='command_lifecycle', session_id=session, command_uuid=guide['uuid'], state='started')
                emit(type='result', session_id=session, user_message_uuids=[original,guide['uuid']],
                    subtype='success', result='guided complete', is_error=False)
            for line in sys.stdin:
                raise RuntimeError('unexpected second guide')
            """);
        using var driver = new ClaudeCliDriver();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var registered = new TaskCompletionSource<ProviderNativeSteerRegistration>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = new ModelSelection("fixture", ProviderDriverKind.Claude, "claude-opus-5-5", "high");
        var selected = running with { ModelId = "claude-sonnet-4-6" };
        var runId = Guid.NewGuid();
        var request = new ProviderTurnRequest(_temp.FullName, "Start the inert task", running, RuntimeMode.ApprovalRequired,
            InteractionMode.Default, new(executable, [], new Dictionary<string, string>
            { ["STEER_FIXTURE_MODE"] = mode, ["CLAUDE_CONFIG_DIR"] = _temp.FullName }),
            ConversationOwnerId: "local-thread", NativeSteerRunId: runId,
            RegisterNativeSteer: value => { if (value is not null) registered.TrySetResult(value); });
        var events = new List<ProviderStreamEvent>();
        var completion = ExecutableFixture.RunAsync(async () =>
        {
            await foreach (var evt in driver.ExecuteTurnAsync(request, deadline.Token))
            {
                events.Add(evt);
                if (evt is { Kind: ProviderStreamEventKind.TextDelta, Text: "Opus is running" }) ready.TrySetResult();
            }
        });
        try
        {
            var started = await Task.WhenAny(ready.Task, completion).WaitAsync(deadline.Token);
            Assert.True(started == ready.Task, "The original exact Opus stream must be alive before guiding");
            var active = await registered.Task.WaitAsync(deadline.Token);
            Assert.Equal(Session, active.Identity.ThreadId);
            Assert.Equal(runId, active.Identity.RunId);
            var admission = new NativeSteerAdmission(active.Identity, new(selected, request.RuntimeMode, request.InteractionMode),
                true, false, false, false);
            var outcome = await active.Lease.TrySendAsync("Which model are you?", true, () => admission, deadline.Token);
            Assert.Equal(expected, outcome);
            if (mode == "rejected") Assert.False(active.Lease.IsAvailable);
            File.WriteAllText(Path.Combine(_temp.FullName, "guide-settled"), "");
            await completion.WaitAsync(deadline.Token);
            var frames = File.ReadAllLines(Path.Combine(_temp.FullName, "model-wire.ndjson")).Select(line =>
            {
                using var doc = JsonDocument.Parse(line);
                return doc.RootElement.Clone();
            }).ToArray();
            Assert.Equal(mode == "accepted" ? 5 : 4, frames.Length);
            Assert.Equal("set_model", frames[2].GetProperty("request").GetProperty("subtype").GetString());
            Assert.Equal("apply_flag_settings", frames[3].GetProperty("request").GetProperty("subtype").GetString());
            if (mode == "accepted") Assert.Equal("Which model are you?", frames[4].GetProperty("message").GetProperty("content").GetString());
            Assert.Equal(mode == "accepted" ? "guided complete" : "original complete",
                Assert.Single(events, evt => evt.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error).Text);
        }
        finally
        {
            deadline.Cancel();
            try { await completion; } catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        }
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
