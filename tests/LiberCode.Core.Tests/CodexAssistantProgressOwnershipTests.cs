using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexAssistantProgressOwnershipTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task OnlyOwnedLocalItemCompletionAndSameTurnWorkCarryAnnouncementMetadata(bool owner, bool delegated)
    {
        if (OperatingSystem.IsWindows()) return; // Existing POSIX-only executable fixture convention.
        var root = Directory.CreateTempSubdirectory("libercode-codex-assistant-progress-");
        try
        {
            var binary = Path.Combine(root.FullName, "fake-codex");
            var wire = Path.Combine(root.FullName, "wire.jsonl");
            // Static stdio replay only: no real provider, shell tool, network, or MCP bridge.
            await ExecutableFixture.WriteAsync(binary, """
                #!/bin/sh
                [ "$1" = app-server ] || exit 2
                take() { IFS= read -r line || exit 3; printf '%s\n' "$line" >> "$CAPTURE"; }
                emit() { printf '%s\n' "$1"; }
                take
                emit '{"id":1,"result":{}}'
                take
                take
                emit '{"id":2,"result":{"thread":{"id":"active-thread"}}}'
                take
                emit '{"id":3,"result":{"turn":{"id":"active-turn"}}}'
                emit '{"method":"item/agentMessage/delta","params":{"threadId":"active-thread","turnId":"active-turn","itemId":"first","delta":"First"}}'
                emit '{"method":"item/completed","params":{"threadId":"different-thread","turnId":"active-turn","item":{"type":"agentMessage","id":"first","text":"Foreign thread","phase":"partial_answer"}}}'
                emit '{"method":"item/completed","params":{"threadId":"active-thread","turnId":"different-turn","item":{"type":"agentMessage","id":"first","text":"Foreign turn","phase":"partial_answer"}}}'
                emit '{"method":"item/started","params":{"threadId":"active-thread","turnId":"different-turn","item":{"type":"commandExecution","id":"different-command","command":"Foreign work"}}}'
                emit '{"method":"item/completed","params":{"threadId":"active-thread","turnId":"active-turn","item":{"type":"agentMessage","id":"first","text":"First","phase":"partial_answer"}}}'
                emit '{"method":"item/started","params":{"threadId":"active-thread","item":{"type":"commandExecution","id":"legacy-command","command":"Legacy work"}}}'
                emit '{"method":"item/started","params":{"threadId":"active-thread","turnId":"active-turn","item":{"type":"commandExecution","id":"current-command","command":"Current work"}}}'
                emit '{"method":"item/agentMessage/delta","params":{"threadId":"active-thread","turnId":"active-turn","itemId":"closing","delta":"Closing"}}'
                emit '{"method":"item/completed","params":{"threadId":"active-thread","turnId":"active-turn","item":{"type":"agentMessage","id":"closing","text":"Closing","phase":"final_answer"}}}'
                emit '{"method":"item/completed","params":{"threadId":"active-thread","turnId":"active-turn","item":{"type":"agentMessage","id":"async-note","text":"Asynchronous","phase":"partial_answer","delivery":"async"}}}'
                emit '{"method":"turn/completed","params":{"threadId":"active-thread","turn":{"id":"active-turn","status":"completed"}}}'
                """ + "\n");

            var request = new ProviderTurnRequest(root.FullName, "Synthetic context",
                new("progress-fixture", ProviderDriverKind.Codex, "fixture-model", ""),
                RuntimeMode.ApprovalRequired, InteractionMode.Default,
                new(binary, [], new Dictionary<string, string> { ["CAPTURE"] = wire }),
                IsDelegated: delegated, ConversationOwnerId: owner ? "local-conversation" : null,
                CodexThreadReuseScope: owner ? "local-scope" : null);

            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var driver = new CodexCliDriver();
            var events = new List<ProviderStreamEvent>();
            await foreach (var evt in driver.ExecuteTurnAsync(request, stop.Token)) events.Add(evt);

            Assert.DoesNotContain(events, evt => evt.Kind == ProviderStreamEventKind.Error);
            Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
            var first = Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.TextDelta && evt.Text == "First");
            var closing = Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.TextDelta && evt.Text == "Closing");
            var legacy = Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.ToolCallStarted && evt.ActivityId == "legacy-command");
            var tool = Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.ToolCallStarted && evt.ActivityId == "current-command");
            Assert.DoesNotContain(events, evt => evt.ActivityId == "different-command");
            Assert.False(HasOwnedContinuation(legacy));
            var completions = events.Where(evt => evt.Kind.ToString() == "OwnedAssistantMessageCompleted").ToArray();

            if (owner && !delegated)
            {
                Assert.Equal("first", OwnedItem(first));
                Assert.Equal("closing", OwnedItem(closing)); // Deltas alone cannot imply completion.
                var settled = Assert.Single(completions);
                Assert.Equal("first", OwnedItem(settled));
                Assert.Equal("active-turn", settled.NativeTurnId);
                Assert.Empty(settled.Text); // Never duplicate the streamed reply.
                Assert.True(HasOwnedContinuation(tool));
                Assert.Equal("active-turn", tool.NativeTurnId);
                Assert.True(events.IndexOf(first) < events.IndexOf(settled));
                Assert.True(events.IndexOf(settled) < events.IndexOf(tool));
            }
            else
            {
                Assert.Null(OwnedItem(first));
                Assert.Null(OwnedItem(closing));
                Assert.Empty(completions);
                Assert.False(HasOwnedContinuation(tool));
            }

            var methods = (await File.ReadAllLinesAsync(wire, stop.Token)).Select(line =>
            {
                using var json = JsonDocument.Parse(line);
                return json.RootElement.GetProperty("method").GetString();
            });
            Assert.Equal(["initialize", "initialized", "thread/start", "turn/start"], methods);
        }
        finally { root.Delete(recursive: true); }

        // Keep the focused witness compilable with the old provider assembly.
        static string? OwnedItem(ProviderStreamEvent evt) =>
            typeof(ProviderStreamEvent).GetProperty("OwnedAssistantItemId")?.GetValue(evt) as string;
        static bool HasOwnedContinuation(ProviderStreamEvent evt) =>
            typeof(ProviderStreamEvent).GetProperty("IsOwnedAssistantContinuationWork")?.GetValue(evt) is true;
    }
}
