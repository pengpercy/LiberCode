using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexManualResumeTests
{
    [Theory]
    [InlineData("resume")]
    [InlineData("owner-changed")]
    [InlineData("scope-changed")]
    [InlineData("approval-changed")]
    [InlineData("no-history")]
    [InlineData("pending-text")]
    [InlineData("attached-file")]
    [InlineData("plain-empty")]
    [InlineData("native-id-changed")]
    [InlineData("owner-lost-after-load")]
    [InlineData("missing-admission")]
    [InlineData("writer-busy")]
    [InlineData("writer-wrong-thread")]
    [InlineData("writer-wrong-code")]
    [InlineData("writer-stale-response")]
    public async Task ExplicitContinuationUsesAnEmptyInputOnOnlyTheExistingOwnedNativeSession(string scenario)
    {
        if (OperatingSystem.IsWindows()) return;
        const string session = "native-fixture";
        const string owner = "app-conversation-fixture";
        const string scope = "same-launch-and-credential-scope";
        var temp = Directory.CreateTempSubdirectory("libercode-codex-native-resume-fixture-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(temp.FullName, "fixture"), """
                #!/bin/sh
                while IFS= read -r line; do
                  printf '%s\n' "$line" >> "$CODEX_HOME/wire"
                  id=${line#*\"id\":}; id=${id%%,*}
                  case "$line" in
                    *'"method":"initialize"'*)
                      printf '{"id":%s,"result":{"userAgent":"fixture/0.156.1"}}\n' "$id" ;;
                    *'"method":"initialized"'*) ;;
                    *'"method":"thread/resume"'*)
                      if [ "$CASE" = writer-busy ]; then
                        printf '{"id":%s,"error":{"code":-32600,"message":"thread native-fixture already has an active writer"}}\n' "$id"
                        continue
                      fi
                      if [ "$CASE" = writer-wrong-thread ]; then
                        printf '{"id":%s,"error":{"code":-32600,"message":"thread other-fixture already has an active writer"}}\n' "$id"
                        continue
                      fi
                      if [ "$CASE" = writer-wrong-code ]; then
                        printf '{"id":%s,"error":{"code":-32603,"message":"thread native-fixture already has an active writer"}}\n' "$id"
                        continue
                      fi
                      if [ "$CASE" = writer-stale-response ]; then
                        printf '%s\n' '{"id":991,"error":{"code":-32600,"message":"thread native-fixture already has an active writer"}}'
                        printf '{"id":%s,"error":{"code":-32600,"message":"PRIVATE-ERROR-SENTINEL"}}\n' "$id"
                        continue
                      fi
                      if [ "$CASE" = native-id-changed ]; then
                        printf '{"id":%s,"result":{"thread":{"id":"native-replacement"}}}\n' "$id"
                      else
                        printf '{"id":%s,"result":{"thread":{"id":"native-fixture","turns":[]}}}\n' "$id"
                      fi ;;
                    *'"method":"turn/start"'*)
                      printf '{"id":%s,"result":{"turn":{"id":"owned-next-turn"}}}\n' "$id"
                      printf '%s\n' '{"method":"turn/completed","params":{"threadId":"foreign-thread","turn":{"id":"owned-next-turn","status":"failed"}}}'
                      printf '%s\n' '{"method":"turn/completed","params":{"threadId":"native-fixture","turn":{"id":"foreign-turn","status":"failed"}}}'
                      printf '%s\n' '{"method":"turn/completed","params":{"threadId":"native-fixture","turn":{"id":"owned-next-turn","status":"completed"}}}'
                      ;;
                    *) exit 7 ;;
                  esac
                done
                """ + "\n");
            var selection = new ModelSelection("test-codex", ProviderDriverKind.Codex, "fixture-model", "");
            var config = new ProviderConfiguration(BinaryPath: executable, HomePath: temp.FullName);
            var launch = new ProviderLaunch(executable, [], new Dictionary<string, string> { ["CODEX_HOME"] = temp.FullName, ["CASE"] = scenario });
            var request = new ProviderTurnRequest(temp.FullName, scenario == "pending-text" ? "Must not send" : "", selection,
                scenario == "approval-changed" ? RuntimeMode.FullAccess : RuntimeMode.ApprovalRequired,
                InteractionMode.Default, launch, config,
                Attachments: scenario == "attached-file" ? [new MessageAttachment("inert", "text/plain", "unused.fixture")] : null,
                ResumeSessionId: session, ConversationOwnerId: scenario == "owner-changed" ? "another-conversation" : owner,
                CodexThreadReuseScope: scenario == "scope-changed" ? "different-scope" : scope, RequireExactResume: true);
            // Test-only build still exercises old BuildInput instead of failing to bind a new type.
            if (scenario != "plain-empty" && typeof(ProviderTurnRequest).GetProperty("ManualCodexResume") is { } property)
            {
                var anchor = Activator.CreateInstance(property.PropertyType,
                    owner, session, scope, scenario == "no-history" ? "" : "confirmed-local-turn",
                    selection, RuntimeMode.ApprovalRequired, InteractionMode.Default);
                property.SetValue(request, anchor);
                if (scenario != "missing-admission")
                    typeof(ProviderTurnRequest).GetProperty("ConfirmManualCodexResume")?.SetValue(request,
                        (Func<bool>)(() => scenario != "owner-lost-after-load"));
            }

            using var driver = new CodexCliDriver();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var legacyThrow = false;
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var result = new List<ProviderStreamEvent>();
                try
                {
                    await foreach (var item in driver.ExecuteTurnAsync(request, deadline.Token)) result.Add(item);
                }
                catch (InvalidOperationException) when (scenario.StartsWith("writer-", StringComparison.Ordinal))
                {
                    legacyThrow = true;
                    result.Add(new(ProviderStreamEventKind.Error, "Legacy untyped startup rejection"));
                }
                return result;
            });
            var completed = Assert.Single(events, item => item.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error);
            var file = Path.Combine(temp.FullName, "wire");
            var frames = File.Exists(file) ? (await File.ReadAllLinesAsync(file, deadline.Token)).Select(Read).ToArray() : [];
            Assert.DoesNotContain(frames, frame => Method(frame) == "thread/start");
            Assert.DoesNotContain(frames, frame => Method(frame) == "turn/steer");
            if (scenario.StartsWith("writer-", StringComparison.Ordinal))
            {
                Assert.Equal(ProviderStreamEventKind.Error, completed.Kind);
                Assert.DoesNotContain(events, e => e.Kind == ProviderStreamEventKind.SessionIdentity);
                var resume = Assert.Single(frames, f => Method(f) == "thread/resume").GetProperty("params");
                Assert.Equal(session, resume.GetProperty("threadId").GetString());
                Assert.DoesNotContain(frames, f => Method(f) == "turn/start");
                Assert.DoesNotContain("PRIVATE-ERROR-SENTINEL", completed.Text);
                Assert.DoesNotContain("already has an active writer", completed.Text);
                if (scenario == "writer-busy")
                    Assert.True(completed.ResumeRefusal?.ToString() == "CodexManualNativeThreadInUse",
                        "only the correlated exact writer refusal must produce the typed pre-send result");
                else Assert.Null(completed.ResumeRefusal);
                Assert.False(legacyThrow, "manual load failures are reported without an untyped throw or private diagnostics");
                return;
            }
            if (scenario != "resume")
            {
                Assert.Equal(ProviderStreamEventKind.Error, completed.Kind);
                Assert.DoesNotContain(frames, frame => Method(frame) == "turn/start");
                if (scenario == "owner-lost-after-load")
                    Assert.Equal("CodexManualAuthorizationChanged", completed.ResumeRefusal?.ToString());
                else if (scenario == "native-id-changed")
                    Assert.Equal("CodexManualNativeIdentityChanged", completed.ResumeRefusal?.ToString());
                else
                    Assert.Null(completed.ResumeRefusal);
                if (scenario is "native-id-changed" or "owner-lost-after-load")
                    Assert.Single(frames, frame => Method(frame) == "thread/resume");
                else Assert.Empty(frames);
                return;
            }

            Assert.Equal(ProviderStreamEventKind.Completed, completed.Kind);
            var exact = Assert.Single(frames, frame => Method(frame) == "thread/resume").GetProperty("params");
            Assert.Equal(session, exact.GetProperty("threadId").GetString());
            var continuation = Assert.Single(frames, frame => Method(frame) == "turn/start").GetProperty("params");
            Assert.Equal(session, continuation.GetProperty("threadId").GetString());
            Assert.Empty(continuation.GetProperty("input").EnumerateArray());
            Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.SessionIdentity &&
                item.Text == session && item.NativeTurnId == "owned-next-turn");

            static JsonElement Read(string line) { using var doc = JsonDocument.Parse(line); return doc.RootElement.Clone(); }
            static string? Method(JsonElement frame) => frame.TryGetProperty("method", out var method) ? method.GetString() : null;
        }
        finally { temp.Delete(recursive: true); }
    }
}
