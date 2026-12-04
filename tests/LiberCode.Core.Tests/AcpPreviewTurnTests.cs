using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public class AcpPreviewTurnTests
{
    [Theory]
    [InlineData("new", true, true, true)]
    [InlineData("idle", true, true, true)]
    [InlineData("running", true, false, true)]
    [InlineData("idle", false, true, true)]
    [InlineData("v1", true, false, true)]
    [InlineData("idle", true, true, false)]
    public async Task PreviewUsesVersionedTurnsAndNeverReplaysOrSilentlyFallsBack(string setupMode, bool ackFirst, bool startsTurn, bool hasEcho)
    {
        if (OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("libercode-acp-preview-turn-");
        try
        {
            var binary = Path.Combine(folder.FullName, "fixture");
            await File.WriteAllTextAsync(binary, """
                #!/bin/sh
                IFS= read -r init || exit 2
                printf '%s\n' "$init" > init.json
                if [ __SETUP__ = v1 ]; then
                    printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
                    IFS= read -r fallback && printf '%s\n' "$fallback" > fallback.json
                    exit 0
                fi
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":2,"info":{"name":"fixture","version":"1"},"capabilities":{"session":{}}}}'
                IFS= read -r session || exit 3
                printf '%s\n' "$session" > session.json
                if [ __SETUP__ = new ]; then
                    printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session"}}'
                else
                    printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"state_update","state":"__SETUP__"}}}'
                    printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{}}'
                fi
                IFS= read -r prompt || exit 4
                printf '%s\n' "$prompt" > prompt.json
                ack() {
                    printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"messageId":"user-message"}}'
                }
                if [ __ACK__ = first ]; then ack; fi
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/request_permission","id":99,"params":{"sessionId":"fixture-session","title":"test","options":[{"kind":"allow_always","optionId":"always"},{"kind":"allow_once","optionId":"once"}]}}'
                IFS= read -r response || exit 5
                printf '%s\n' "$response" > approval.json
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"state_update","state":"running"}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"user_message","messageId":"old-user","content":[{"type":"text","text":"history"}]}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"agent_message","messageId":"old","content":[{"type":"text","text":"stale before current work"}]}}}'
                if [ __ECHO__ = yes ]; then
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"user_message","messageId":"user-message","content":[{"type":"text","text":"latest input"}]}}}'
                fi
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"state_update","state":"running"}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"stray","update":{"sessionUpdate":"state_update","state":"idle","stopReason":"end_turn"}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"agent_message_chunk","messageId":"item","content":{"type":"text","text":"draft"}}}}'
                if [ __ACK__ = first ] && [ __ECHO__ = yes ]; then
                  while [ ! -f draft-observed ]; do sleep 0.02; done
                else
                  sleep 0.05
                  if [ -f draft-observed ]; then exit 6; fi
                fi
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"agent_message","messageId":"item"}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"agent_message","messageId":"temporary","content":[{"type":"text","text":"remove me"}]}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"agent_message","messageId":"temporary","content":null}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"agent_message","messageId":"item","content":[{"type":"text","text":"final"}]}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"state_update","state":"idle","stopReason":"end_turn"}}}'
                if [ __ACK__ = last ]; then ack; fi
                """.Replace("__SETUP__", setupMode, StringComparison.Ordinal)
                .Replace("__ACK__", ackFirst ? "first" : "last", StringComparison.Ordinal)
                .Replace("__ECHO__", hasEcho ? "yes" : "no", StringComparison.Ordinal) + "\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var request = new ProviderTurnRequest(folder.FullName, "latest input",
                new("fixture", ProviderDriverKind.AcpRegistry, "default", ""), RuntimeMode.FullAccess, InteractionMode.Default,
                new(binary, [], new Dictionary<string, string>()), new(AcpV2Preview: true),
                ResumeSessionId: setupMode is "new" or "v1" ? null : "fixture-session");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var events = new List<ProviderStreamEvent>();
            await foreach (var item in new AcpClientDriver(ProviderDriverKind.AcpRegistry).ExecuteTurnAsync(request, timeout.Token))
            {
                events.Add(item);
                if (item.Kind == ProviderStreamEventKind.TextDelta && item.Text == "draft")
                    await File.WriteAllTextAsync(Path.Combine(folder.FullName, "draft-observed"), "", timeout.Token);
            }

            using var init = Read("init");
            Assert.Equal(2, init.RootElement.GetProperty("params").GetProperty("protocolVersion").GetInt32());
            Assert.False(File.Exists(Path.Combine(folder.FullName, "fallback.json")));
            if (!startsTurn)
            {
                Assert.DoesNotContain(events, item => item.Kind == ProviderStreamEventKind.Completed);
                Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.Error);
                Assert.False(File.Exists(Path.Combine(folder.FullName, "prompt.json")));
                return;
            }
            using var session = Read("session");
            Assert.Equal(setupMode == "new" ? "session/new" : "session/resume",
                session.RootElement.GetProperty("method").GetString());
            Assert.False(session.RootElement.GetProperty("params").TryGetProperty("replayFrom", out _));
            using var prompt = Read("prompt");
            var args = prompt.RootElement.GetProperty("params");
            Assert.True(Guid.TryParse(args.GetProperty("idempotencyKey").GetString(), out _));
            Assert.Equal("latest input", args.GetProperty("prompt")[0].GetProperty("text").GetString());
            using var approval = Read("approval");
            Assert.Equal("cancelled", approval.RootElement.GetProperty("result").GetProperty("outcome").GetProperty("outcome").GetString());
            Assert.DoesNotContain(events, item => item.Kind == ProviderStreamEventKind.ApprovalRequired);
            if (!hasEcho)
            {
                Assert.DoesNotContain(events, item => item.Kind == ProviderStreamEventKind.TextDelta);
                Assert.Equal(ProviderStreamEventKind.Error, events[^1].Kind);
                Assert.Contains("未按 ACP v2", events[^1].Text);
                return;
            }
            Assert.Collection(events.Where(item => item.Kind == ProviderStreamEventKind.TextDelta),
                draft => { Assert.Equal("draft", draft.Text); Assert.Equal("item", draft.MessageId); Assert.False(draft.ReplacesMessage); },
                temp => { Assert.Equal("remove me", temp.Text); Assert.Equal("temporary", temp.MessageId); Assert.True(temp.ReplacesMessage); },
                clear => { Assert.Empty(clear.Text); Assert.Equal("temporary", clear.MessageId); Assert.True(clear.ReplacesMessage); },
                final => { Assert.Equal("final", final.Text); Assert.Equal("item", final.MessageId); Assert.True(final.ReplacesMessage); });
            Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);

            JsonDocument Read(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(folder.FullName, name + ".json")));
        }
        finally { folder.Delete(recursive: true); }
    }
    [Fact]
    public async Task CancellingSubmittedPromptSendsSessionCancelWithoutReplaying()
    {
        if (OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("libercode-acp-preview-cancel-");
        try
        {
            var binary = Path.Combine(folder.FullName, "fixture");
            var submitted = Path.Combine(folder.FullName, "submitted");
            var cancelled = Path.Combine(folder.FullName, "cancelled");
            await File.WriteAllTextAsync(binary, """
                #!/bin/sh
                IFS= read -r init || exit 2
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":2,"info":{"name":"fixture","version":"1"},"capabilities":{"session":{}}}}'
                IFS= read -r session || exit 3
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session"}}'
                IFS= read -r prompt || exit 4
                printf '%s\n' "$prompt" > submitted
                IFS= read -r cancel || exit 5
                printf '%s\n' "$cancel" > cancelled
                """ + "\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var request = new ProviderTurnRequest(folder.FullName, "input",
                new("fixture", ProviderDriverKind.AcpRegistry, "default", ""), RuntimeMode.FullAccess, InteractionMode.Default,
                new(binary, [], new Dictionary<string, string>()), new(AcpV2Preview: true));
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var activity = Consume();
            while (!File.Exists(submitted) && !activity.IsCompleted) await Task.Delay(20, stop.Token);
            Assert.True(File.Exists(submitted));
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => activity);
            using var cancellation = JsonDocument.Parse(await File.ReadAllTextAsync(cancelled));
            Assert.Equal("session/cancel", cancellation.RootElement.GetProperty("method").GetString());
            Assert.False(cancellation.RootElement.TryGetProperty("id", out _));
            Assert.Equal("fixture-session", cancellation.RootElement.GetProperty("params").GetProperty("sessionId").GetString());

            async Task Consume()
            {
                await foreach (var _ in new AcpClientDriver(ProviderDriverKind.AcpRegistry).ExecuteTurnAsync(request, stop.Token)) { }
            }
        }
        finally { folder.Delete(recursive: true); }
    }

}
