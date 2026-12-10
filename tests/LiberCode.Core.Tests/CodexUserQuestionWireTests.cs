using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Core.Tests;

public sealed class CodexUserQuestionWireTests
{
    [Theory]
    [InlineData("answer")]
    [InlineData("padded-native-id")]
    [InlineData("free")]
    [InlineData("cancel")]
    [InlineData("secret")]
    [InlineData("resolved")]
    public async Task CodexQuestionUsesDedicatedRpcExactlyOnce(string scenario)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-question-");
        try
        {
            var path = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "codex-fixture"), Script);
            using var driver = new CodexCliDriver();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            ProviderNativeSteerRegistration? registration = null;
            var request = new ProviderTurnRequest(root.FullName, "first fixture prompt", new("fixture", ProviderDriverKind.Codex, "fixture-model", ""),
                RuntimeMode.ApprovalRequired, scenario == "free" ? InteractionMode.Default : InteractionMode.Plan,
                new(path, [], new Dictionary<string, string> { ["CODEX_HOME"] = root.FullName, ["QUESTION_CASE"] = scenario }),
                new(BinaryPath: path, HomePath: root.FullName), Orchestrator: new("/fixture/bridge", []),
                ConversationOwnerId: "question-fixture-owner", CodexThreadReuseScope: "known-question-scope",
                NativeSteerRunId: Guid.NewGuid(), RegisterNativeSteer: current => registration = current);

            var seen = new List<ProviderStreamEvent>();
            var answer = scenario == "free" ? "custom sample \"line\"\nsecond line" : "Strict schemas (Recommended)";
            var expectedQuestionId = scenario == "padded-native-id" ? " choice " : "schema_preference";
            ProviderUserQuestion? active = null;
            await foreach (var evt in driver.ExecuteTurnAsync(request, timeout.Token))
            {
                seen.Add(evt);
                if (evt.Kind != ProviderStreamEventKind.UserQuestionRequired) continue;
                active = Assert.IsType<ProviderUserQuestion>(evt.UserQuestion);
                var question = Assert.Single(active.Questions);
                Assert.Equal(expectedQuestionId, question.Id);
                if (scenario == "padded-native-id")
                    Assert.False(active.TryAnswer(new Dictionary<string, string> { [expectedQuestionId.Trim()] = answer }));
                Assert.Equal("Fixture", question.Header);
                Assert.Equal(2, question.Options.Count);
                Assert.False(active.TryAnswer(new Dictionary<string, string> { ["other_id"] = "Unmatched text" }));
                if (scenario != "free")
                    Assert.False(active.TryAnswer(new Dictionary<string, string> { [question.Id] = "Unmatched text" }));
                if (scenario == "free")
                {
                    var lease = Assert.IsType<ProviderNativeSteerRegistration>(registration);
                    var admission = new NativeSteerAdmission(lease.Identity,
                        new(request.Selection, request.RuntimeMode, request.InteractionMode), true, false, false, false);
                    Assert.Equal(NativeSteerOutcome.Rejected,
                        await lease.Lease.TrySendAsync("not sent", true, () => admission, timeout.Token));
                }
                if (scenario == "cancel") Assert.True(active.TryCancel());
                else if (scenario != "resolved") Assert.True(active.TryAnswer(new Dictionary<string, string> { [question.Id] = answer }));
            }

            var frames = File.ReadAllLines(Path.Combine(root.FullName, "frames")).Select(Parse).ToArray();
            var turnStart = Assert.Single(frames, frame => frame.Text("method") == "turn/start");
            if (request.InteractionMode == InteractionMode.Plan)
            {
                var parameters = turnStart.GetProperty("params");
                Assert.Equal("plan", parameters.GetProperty("collaborationMode").GetProperty("mode").GetString());
                Assert.Equal("fixture-model", parameters.GetProperty("collaborationMode").GetProperty("settings").GetProperty("model").GetString());
                Assert.Equal("never", parameters.GetProperty("approvalPolicy").GetString());
                Assert.Equal("readOnly", parameters.GetProperty("sandboxPolicy").GetProperty("type").GetString());
            }
            Assert.DoesNotContain(frames, frame => frame.Text("method") == "turn/steer");
            Assert.DoesNotContain(frames, frame => frame.RpcId() == "77");
            Assert.Contains(seen, evt => evt.Kind == ProviderStreamEventKind.Completed);
            Assert.Single(seen, evt => evt.Kind == ProviderStreamEventKind.PlanUpdated);
            Assert.DoesNotContain(seen, evt => evt.Text.Contains(answer, StringComparison.Ordinal) ||
                (evt.Detail?.Contains(answer, StringComparison.Ordinal) ?? false));
            if (scenario == "resolved")
            {
                Assert.DoesNotContain(frames, frame => frame.RpcId() == "0");
                Assert.True(active is null || !active.IsPending);
                return;
            }

            var reply = Assert.Single(frames, frame => frame.RpcId() == "0");
            if (scenario == "secret")
            {
                Assert.Null(active);
                var unavailable = Assert.Single(seen, evt => evt.Kind == ProviderStreamEventKind.UserQuestionUnavailable);
                Assert.Equal("secret", unavailable.Text);
                Assert.Null(unavailable.UserQuestion);
                Assert.Equal(-32602, reply.GetProperty("error").GetProperty("code").GetInt32());
            }
            else
            {
                Assert.Single(seen, evt => evt.Kind == ProviderStreamEventKind.UserQuestionRequired);
                Assert.Same(active, Assert.Single(seen, evt => evt.Kind == ProviderStreamEventKind.UserQuestionResolved).UserQuestion);
                Assert.False(active!.IsPending);
                Assert.False(active.TryAnswer(new Dictionary<string, string> { [expectedQuestionId] = answer }));
                if (scenario == "cancel")
                    Assert.Equal(-32800, reply.GetProperty("error").GetProperty("code").GetInt32());
                else
                {
                    var wireAnswer = Assert.Single(reply.GetProperty("result").GetProperty("answers").EnumerateObject());
                    Assert.Equal(expectedQuestionId, wireAnswer.Name);
                    Assert.Equal(answer, Assert.Single(wireAnswer.Value.GetProperty("answers").EnumerateArray()).GetString());
                }
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private static JsonElement Parse(string line) => ProviderWire.Parse(line);

    private const string Script = """
        #!/bin/sh
        complete() {
          printf '%s\n' '{"method":"turn/completed","params":{"threadId":"native-fixture","turn":{"id":"turn-fixture","status":"completed"}}}'
        }
        while IFS= read -r line; do
          printf '%s\n' "$line" >> "$CODEX_HOME/frames"
          id=${line#*\"id\":}; id=${id%%,*}
          case "$line" in
            *'"method":"initialize"'*) printf '{"id":%s,"result":{"userAgent":"fixture/0.156.1"}}\n' "$id" ;;
            *'"method":"initialized"'*) ;;
            *'"method":"thread/start"'*) printf '{"id":%s,"result":{"thread":{"id":"native-fixture"}}}\n' "$id" ;;
            *'"method":"turn/start"'*)
              printf '{"id":%s,"result":{"turn":{"id":"turn-fixture"}}}\n' "$id"
              printf '%s\n' '{"method":"item/completed","params":{"threadId":"foreign-thread","turnId":"turn-fixture","item":{"type":"plan","id":"foreign","text":"Do not display."}}}'
              printf '%s\n' '{"method":"item/completed","params":{"threadId":"native-fixture","turnId":"turn-fixture","item":{"type":"plan","id":"our-plan","text":"A requested plan."}}}'
              printf '%s\n' '{"id":77,"method":"item/tool/requestUserInput","params":{"threadId":"foreign-thread","turnId":"turn-fixture","itemId":"foreign","questions":[]}}'
              secret=false; other=false; question_id=schema_preference
              [ "$QUESTION_CASE" != padded-native-id ] || question_id=' choice '
              [ "$QUESTION_CASE" != secret ] || secret=true
              [ "$QUESTION_CASE" != free ] || other=true
              printf '{"id":0,"method":"item/tool/requestUserInput","params":{"threadId":"native-fixture","turnId":"turn-fixture","itemId":"question-item","questions":[{"id":"%s","header":"Fixture","question":"Which option?","isSecret":%s,"isOther":%s,"options":[{"label":"Strict schemas (Recommended)","description":"Validate"},{"label":"UI flexibility","description":"Vary"}]}],"isBlocking":true,"autoResolutionMs":null}}\n' "$question_id" "$secret" "$other"
              if [ "$QUESTION_CASE" = resolved ]; then
                printf '%s\n' '{"method":"serverRequest/resolved","params":{"threadId":"native-fixture","requestId":0}}'
                complete
              fi ;;
            *'"id":0,'*)
              printf '%s\n' '{"id":0,"method":"item/tool/requestUserInput","params":{"threadId":"native-fixture","turnId":"turn-fixture","itemId":"duplicate","questions":[]}}'
              complete ;;
            *'"method":"thread/unsubscribe"'*)
              printf '{"id":%s,"result":{"status":"unsubscribed"}}\n' "$id"
              printf '%s\n' '{"method":"thread/closed","params":{"threadId":"native-fixture"}}' ;;
            *) exit 17 ;;
          esac
        done
        """;
}
