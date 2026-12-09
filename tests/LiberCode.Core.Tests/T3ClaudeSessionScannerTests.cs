using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ClaudeSessionScannerTests
{
    [Fact]
    public async Task StripsOnlyExactScratchReminderAndPreservesTheUserText()
    {
        const string reminder = "<system-reminder>\nThe user started this session without choosing a project folder, so your working directory is a scratch workspace the app created for it: /fixture.\n</system-reminder>";
        const string quoted = "<system-reminder>Example quoted by the user</system-reminder>";
        const string indented = "    const answer = 42;\n    console.log(answer);";
        const string notification = "<task-notification>example</task-notification>\nExplain this XML.";
        var history = await ScanAndRead(["{malformed", User(reminder), User(reminder + "\nReview the fixture."),
            User(reminder + "\r\n" + indented), User(reminder + "\n" + notification), User(quoted), Assistant("Fixture answer")]);
        Assert.Equal("Review the fixture.", history.Candidate.Title);
        Assert.Equal(["Review the fixture.", indented, notification, quoted, "Fixture answer"],
            history.Messages.Select(message => message.Content));
    }

    [Fact]
    public async Task ProjectPreambleIsNotATitleAndOriginalTranscriptTextStaysVisible()
    {
        const string tag = """<project id="chan_fixture" type="project">""";
        var context = tag + "\nSynthetic project context\n</project>";
        var request = context + "\nReview the fixture.";
        var history = await ScanAndRead([User(tag), User(context), User(request), Assistant("Fixture answer")]);
        Assert.Equal("Review the fixture.", history.Candidate.Title);
        Assert.Equal([tag, context, request, "Fixture answer"], history.Messages.Select(message => message.Content));
    }

    [Fact]
    public async Task SyntheticDiagnosticsStayVisibleWithoutBecomingTheResumeModel()
    {
        var history = await ScanAndRead(["{malformed", """{"aiTitle":"Review the fixture"}""", User("A real request"),
            """{"type":"user","message":{"content":[{"type":"tool_result","text":"Not a request"}]}}""",
            Assistant("Real response", "claude-sonnet-5"), Assistant("Provider request failed", "<synthetic>")]);
        Assert.Equal("Review the fixture", history.Candidate.Title);
        Assert.Equal("claude-sonnet-5", history.Model);
        Assert.Equal(["A real request", "Real response", "Provider request failed"], history.Messages.Select(message => message.Content));
        Assert.Equal(["user", "assistant", "assistant"], history.Messages.Select(message => message.Role));
    }

    private static string User(string content) => JsonSerializer.Serialize(new
    {
        type = "user", message = new { content },
    });

    private static string Assistant(string content, string model = "fixture-model") => JsonSerializer.Serialize(new
    {
        type = "assistant", message = new { content, model },
    });

    private static async Task<NativeSessionHistory> ScanAndRead(string[] records)
    {
        var home = Directory.CreateTempSubdirectory("libercode-claude-scanner-");
        try
        {
            var repo = home.CreateSubdirectory("fixture-workspace");
            var directory = home.CreateSubdirectory("projects").CreateSubdirectory("fixture");
            var provider = new ProviderInstanceInfo("fixture", ProviderDriverKind.Claude, "Claude", "", false, false, [],
                new ProviderConfiguration(HomePath: home.FullName));
            var header = JsonSerializer.Serialize(new { type = "metadata", sessionId = "fixture-session", cwd = repo.FullName });
            await File.WriteAllLinesAsync(Path.Combine(directory.FullName, "fixture-session.jsonl"), [header, ..records]);
            var setup = new ProviderSetup(home.FullName);
            var scanned = Assert.Single(await setup.ScanNativeSessionsAsync(provider, CancellationToken.None));
            Assert.Equal(repo.FullName, scanned.Folder);
            Assert.Equal("fixture-session", scanned.Id);
            return await setup.ReadNativeSessionAsync(scanned, CancellationToken.None);
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }
}
