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
    [InlineData("meter-unattributed", NativeSteerOutcome.AcceptedInSession)]
    public async Task UsesNextPriorityAndOnlyAcknowledgesAnExactRootSdkReceipt(string scenario, NativeSteerOutcome expected)
    {
        if (OperatingSystem.IsWindows()) return;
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
            emit(type="stream_event", session_id=session, user_message_uuid=first_id, event={"delta":{"text":"original output"}})
            second = read()
            pathlib.Path("wire").write_text(json.dumps([first, second]))
            steer_id = second["uuid"]
            emit(type="command_lifecycle", command_uuid=steer_id, state="queued", session_id=session)
            emit(type="command_lifecycle", command_uuid=steer_id, state="started", session_id=session, parent_tool_use_id="not-the-root")
            emit(type="command_lifecycle", command_uuid=first_id, state="started", session_id=session)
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
        var launch = new ProviderLaunch(executable, [], new Dictionary<string, string> { ["STEER_FIXTURE_MODE"] = scenario });
        var request = new ProviderTurnRequest(_temp.FullName, "original user prompt", selection,
            RuntimeMode.ApprovalRequired, InteractionMode.Default, launch, ConversationOwnerId: "local-thread",
            NativeSteerRunId: runId, RegisterNativeSteer: registration => { if (registration is not null) seen.TrySetResult(registration); });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var events = new List<ProviderStreamEvent>();
        var completion = ExecutableFixture.RunAsync(async () =>
        {
            await foreach (var item in driver.ExecuteTurnAsync(request, deadline.Token))
            {
                events.Add(item);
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
        var result = await registration.Lease.TrySendAsync("guide the ongoing query", true, () => admission, deadline.Token);
        Assert.Equal(expected, result);
        await completion.WaitAsync(deadline.Token);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_temp.FullName, "wire"), deadline.Token));
        var sent = doc.RootElement.EnumerateArray().ToArray();
        Assert.Equal(2, sent.Length);
        Assert.Equal(registration.Identity.NativeTurnId, sent[0].GetProperty("uuid").GetString());
        Assert.NotEqual(registration.Identity.NativeTurnId, sent[1].GetProperty("uuid").GetString());
        Assert.Equal("next", sent[1].GetProperty("priority").GetString());
        Assert.Equal(Session, sent[1].GetProperty("session_id").GetString());
        Assert.Equal("guide the ongoing query", sent[1].GetProperty("message").GetProperty("content").GetString());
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

    public void Dispose() => _temp.Delete(recursive: true);
}
