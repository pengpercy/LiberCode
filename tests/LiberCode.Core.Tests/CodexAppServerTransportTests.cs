using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexAppServerTransportTests
{
    [Theory]
    [InlineData(null, "XHIGH", "priority", "xhigh", "priority")]
    [InlineData("resume-fixture", "unsupported", "unsupported", null, null)]
    public async Task AppliesSelectedTurnOptionsBeforeProjectingTheMatchingTerminalStream(
        string? resume, string requestedEffort, string tier, string? sentEffort, string? sentTier)
    {
        if (OperatingSystem.IsWindows()) return; // The transport stub is a local shell script.
        var folder = Directory.CreateTempSubdirectory("libercode-codex-wire-");
        try
        {
            var binary = Path.Combine(folder.FullName, "codex-fixture");
            var capture = Path.Combine(folder.FullName, "frames.jsonl");
            await ExecutableFixture.WriteAsync(binary, """
                #!/bin/sh
                [ "$1" = 'app-server' ] || exit 2
                capture() { IFS= read -r line || exit 3; printf '%s\n' "$line" >> "$CAPTURE"; }
                capture
                printf '%s\n' '{"id":1,"result":{}}'
                capture
                capture
                printf '%s\n' '{"id":2,"result":{"thread":{"id":"active-thread"}}}'
                capture
                printf '%s\n' '{"method":"turn/completed","params":{"threadId":"active-thread","turn":{"id":"different-turn","status":"failed"}}}'
                printf '%s\n' '{"method":"item/agentMessage/delta","params":{"threadId":"different-thread","turnId":"active-turn","itemId":"foreign","delta":"Foreign"}}'
                printf '%s\n' '{"method":"item/agentMessage/delta","params":{"threadId":"active-thread","turnId":"active-turn","itemId":"assistant","delta":"Early "}}'
                printf '%s\n' '{"id":3,"result":{"turn":{"id":"active-turn"}}}'
                printf '%s\n' '{"method":"item/agentMessage/delta","params":{"threadId":"active-thread","turnId":"active-turn","itemId":"assistant","delta":"result"}}'
                printf '%s\n' '{"method":"turn/completed","params":{"threadId":"active-thread","turn":{"id":"active-turn","status":"completed"}}}'
                printf '%s\n' '{"method":"item/agentMessage/delta","params":{"threadId":"active-thread","turnId":"active-turn","itemId":"late","delta":"Late"}}'
                """ + "\n");
            const string model = "fixture-model";
            const string prompt = "Line 1 \"quoted\"\nLine 2";
            var selection = new ModelSelection("custom-codex", ProviderDriverKind.Codex, model, requestedEffort, tier);
            var launch = new ProviderLaunch(binary, [], new Dictionary<string, string> { ["CAPTURE"] = capture });
            var request = new ProviderTurnRequest(folder.FullName, prompt, selection, RuntimeMode.ApprovalRequired,
                InteractionMode.Default, launch, ResumeSessionId: resume);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var observed = new List<ProviderStreamEvent>();
            await foreach (var item in new CodexCliDriver().ExecuteTurnAsync(request, deadline.Token))
                observed.Add(item);

            var frames = (await File.ReadAllLinesAsync(capture)).Select(Parse).ToArray();
            Assert.Equal(["initialize", "initialized", resume is null ? "thread/start" : "thread/resume", "turn/start"],
                frames.Select(frame => frame.GetProperty("method").GetString()));
            var thread = frames[2].GetProperty("params");
            var turn = frames[3].GetProperty("params");
            Assert.Equal(folder.FullName, thread.GetProperty("cwd").GetString());
            Assert.Equal(resume, OptionalString(thread, "threadId"));
            Assert.Equal("active-thread", turn.GetProperty("threadId").GetString());
            Assert.Equal(model, thread.GetProperty("model").GetString());
            Assert.Equal(model, turn.GetProperty("model").GetString());
            Assert.Equal(sentEffort, OptionalString(turn, "effort"));
            Assert.Equal(sentTier, OptionalString(turn, "serviceTier"));
            Assert.Equal("untrusted", turn.GetProperty("approvalPolicy").GetString());
            Assert.Equal("readOnly", turn.GetProperty("sandboxPolicy").GetProperty("type").GetString());
            var input = Assert.Single(turn.GetProperty("input").EnumerateArray());
            Assert.Equal("text", input.GetProperty("type").GetString());
            Assert.Equal(prompt, input.GetProperty("text").GetString());

            Assert.Equal([ProviderStreamEventKind.StartupPhase, ProviderStreamEventKind.SessionIdentity,
                ProviderStreamEventKind.TextDelta, ProviderStreamEventKind.TextDelta, ProviderStreamEventKind.Completed],
                observed.Select(item => item.Kind));
            Assert.Equal(resume is null ? "starting" : "resume", observed[0].Text);
            Assert.Equal("active-thread", observed[1].Text);
            Assert.Equal("Early result", observed[2].Text + observed[3].Text);
        }
        finally { folder.Delete(recursive: true); }

        static JsonElement Parse(string line)
        {
            using var json = JsonDocument.Parse(line);
            return json.RootElement.Clone();
        }

        static string? OptionalString(JsonElement frame, string field) =>
            frame.TryGetProperty(field, out var property) ? property.GetString() : null;
    }
}
