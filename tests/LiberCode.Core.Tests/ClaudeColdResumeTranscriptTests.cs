using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeColdResumeTranscriptTests
{
    [Theory]
    [InlineData("metadata", false, "EmptyClaudeTranscript")]
    [InlineData("saved", false, null)]
    [InlineData("missing", false, null)]
    [InlineData("missing", true, "MissingImportedClaudeTranscript")]
    [InlineData("copied", true, null)]
    [InlineData("incomplete", false, null)]
    [InlineData("incomplete", true, "MissingImportedClaudeTranscript")]
    [InlineData("damaged-with-message", true, null)]
    public async Task RoutesOnlyResumableColdClaudeSessionsToTheCli(string transcript, bool imported, string? refused)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-claude-cold-resume-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            const string known = "fixture-native-session";
            var config = Directory.CreateDirectory(Path.Combine(root.FullName, "synthetic Claude profile"));
            var project = Directory.CreateDirectory(Path.Combine(config.FullName, "projects", "first-workspace-alias"));
            const string metadata = """
                {"type":"last-prompt","lastPrompt":"inert historical marker"}
                {"type":"atis-latch","atis":""}
                {"type":"cost-state","totalCostUSD":0}
                """;
            var firstTranscript = Path.Combine(project.FullName, known + ".jsonl");
            if (transcript is "metadata" or "copied")
                await File.WriteAllTextAsync(firstTranscript, metadata, deadline.Token);
            if (transcript == "incomplete")
                await File.WriteAllTextAsync(firstTranscript, metadata + "\n{\"type\":\"user\"", deadline.Token);
            if (transcript == "damaged-with-message")
                await File.WriteAllTextAsync(firstTranscript,
                    "{broken\n" + """{"type":"assistant","message":{"role":"assistant","content":"synthetic saved request"}}""" + "\n",
                    deadline.Token);
            if (transcript is "saved" or "copied")
            {
                var saved = Directory.CreateDirectory(Path.Combine(config.FullName, "projects", "second-workspace-alias"));
                await File.WriteAllTextAsync(Path.Combine(saved.FullName, known + ".jsonl"),
                    """{"type":"user","message":{"role":"user","content":"synthetic saved request"}}""" + "\n", deadline.Token);
            }
            // A different session with conversation content must never activate this one.
            await File.WriteAllTextAsync(Path.Combine(project.FullName, "foreign-native-session.jsonl"),
                """{"type":"user","message":{"role":"user","content":"foreign fixture"}}""" + "\n", deadline.Token);

            var cli = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fixture"), """
                #!/bin/sh
                printf '%s\n' "$@" > launched.argv
                IFS= read -r initialize || exit 2
                case "$initialize" in *libercode-initialize*) ;; *) exit 3 ;; esac
                printf '%s\n' '{"type":"system","subtype":"init","session_id":"fixture-native-session"}'
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
                IFS= read -r prompt || exit 4
                case "$prompt" in *explicit\ follow-up*) ;; *) exit 5 ;; esac
                printf '%s\n' "$prompt" > submitted.prompt
                printf '%s\n' '{"type":"result","subtype":"success","session_id":"fixture-native-session","result":"continued","is_error":false}'
                """ + "\n");
            var request = new ProviderTurnRequest(root.FullName, "explicit follow-up",
                new("fixture", ProviderDriverKind.Claude, "", ""), RuntimeMode.Auto, InteractionMode.Default,
                new(cli, [], new Dictionary<string, string> { ["CLAUDE_CONFIG_DIR"] = config.FullName }),
                ResumeSessionId: known, ConversationOwnerId: "fixture-thread", RequireExactResume: true);
            // This test-only commit also builds before the imported checkpoint flag exists.
            typeof(ProviderTurnRequest).GetProperty("ImportedNativeSession")?.SetValue(request, imported);

            var received = await ExecutableFixture.RunAsync(async () =>
            {
                var events = new List<ProviderStreamEvent>();
                await foreach (var item in new ClaudeCliDriver().ExecuteTurnAsync(request, deadline.Token)) events.Add(item);
                return events;
            });
            var terminal = Assert.Single(received, item => item.Kind is ProviderStreamEventKind.Completed or ProviderStreamEventKind.Error);
            var launchPath = Path.Combine(root.FullName, "launched.argv");
            var promptPath = Path.Combine(root.FullName, "submitted.prompt");
            if (refused is not null)
            {
                Assert.Equal(ProviderStreamEventKind.Error, terminal.Kind);
                Assert.Equal(refused, typeof(ProviderStreamEvent).GetProperty("ResumeRefusal")?.GetValue(terminal)?.ToString());
                Assert.Contains("未发送消息", terminal.Text);
                Assert.DoesNotContain("inert historical marker", terminal.Text);
                Assert.False(File.Exists(launchPath));
                Assert.False(File.Exists(promptPath));
                return;
            }

            Assert.Equal(ProviderStreamEventKind.Completed, terminal.Kind);
            Assert.Contains(received, item => item.Kind == ProviderStreamEventKind.SessionIdentity && item.Text == known);
            var argv = await File.ReadAllLinesAsync(launchPath, deadline.Token);
            var resume = Array.IndexOf(argv, "--resume");
            Assert.True(resume >= 0);
            Assert.Equal(known, argv[resume + 1]);
            Assert.DoesNotContain("--session-id", argv);
            var submitted = await File.ReadAllTextAsync(promptPath, deadline.Token);
            Assert.Contains("explicit follow-up", submitted);
            Assert.DoesNotContain("synthetic saved request", submitted);
            Assert.DoesNotContain("foreign fixture", submitted);
        }
        finally { root.Delete(recursive: true); }
    }
}
