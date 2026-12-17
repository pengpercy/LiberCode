using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerPromptHistoryTests
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void FiltersNonComposerEntriesAndOnlyCollapsesAdjacentDuplicates()
    {
        var turns = new[]
        {
            Turn("first", "build\nall"),
            Turn("middle", "review"),
            Turn("failed", "build\nall", new(Selection, null, null, Status: ThreadStatus.Failed, Started: false)),
            Turn("wake", "received agent update", new(Selection, null, null, IsAgentWake: true)),
            Turn("incoming", "instructions from another conversation", new(Selection, null, null, SenderThreadId: "sender")),
            Turn("mailbox", "delivered externally", new(Selection, null, null, DeliveryRunId: "delivery")),
            Turn("file", "") with { Attachments = [new("image.png", "image/png", "/somewhere/image.png")] },
            Turn("latest", "build\nall") with { ReplyTo = new("thread", "first", "Don't include this excerpt.") }
        };

        Assert.Equal(
            [new("latest", "build\nall"), new("middle", "review"), new("first", "build\nall")],
            ComposerPromptHistory.NewestFirst(turns).ToArray());
        Assert.Equal(" exact ", Assert.Single(ComposerPromptHistory.NewestFirst([Turn("one", " exact ")])).Text);
        Assert.Equal("failed", Assert.Single(ComposerPromptHistory.NewestFirst([turns[2]])).TurnId);
    }

    [Fact]
    public void WalksBothWaysAcrossUnrenderedTurnsAndReturnsToEmpty()
    {
        var turns = Enumerable.Range(0, 25).Select(i => Turn($"turn-{i}", $"prompt {i}")).ToArray();
        Assert.False(ComposerPromptHistory.TryStep(turns, null, backward: false, out _));
        Assert.False(ComposerPromptHistory.TryStep([], null, backward: true, out _));
        Assert.True(ComposerPromptHistory.TryStep(turns, null, backward: true, out var position));
        Assert.Equal("prompt 24", position?.Text);
        Assert.True(ComposerPromptHistory.TryStep(turns, position, backward: false, out var empty));
        Assert.Null(empty);

        for (var i = 23; i >= 0; i--)
        {
            Assert.True(ComposerPromptHistory.TryStep(turns, position, backward: true, out position));
            Assert.Equal($"prompt {i}", position?.Text);
        }
        Assert.False(ComposerPromptHistory.TryStep(turns, position, backward: true, out _));
        Assert.True(ComposerPromptHistory.TryStep(turns, position, backward: false, out position));
        Assert.Equal("prompt 1", position?.Text);
    }

    [Fact]
    public void ARewoundOrReplacedHistoryPositionCanBeDismissedButDoesNotJumpToAnotherPrompt()
    {
        var position = new ComposerHistoryEntry("old", "deleted message");
        var turns = new[] { Turn("new", "that is not the recalled message") };
        Assert.False(ComposerPromptHistory.TryStep(turns, position, backward: true, out _));
        Assert.True(ComposerPromptHistory.TryStep(turns, position, backward: false, out var next));
        Assert.Null(next);
    }

    [Fact]
    public void RecallsLiteralAuthorTextWithoutDanglingTerminalOrImageMarkers()
    {
        const string image = "![image](t3-context://v1/image/img-1)";
        const string body = "Look at [Terminal](t3-context://v1/terminal/term-1) please\n    indented  code\n" + image;
        var turns = new[] { Turn("body", body), Turn("image", image) };

        Assert.Equal(new ComposerHistoryEntry("body", "Look at please\n    indented  code"),
            Assert.Single(ComposerPromptHistory.NewestFirst(turns)));
        Assert.Empty(ComposerPromptHistory.NewestFirst([turns[1]]));
        Assert.Equal(body, turns[0].UserMessage);
        Assert.Equal(image, turns[1].UserMessage);
    }

    [Fact]
    public void KeepsAuthoredMarkersInCodeAndPreservesLiteralLineSeparators()
    {
        const string chip = "[Terminal](t3-context://v1/terminal/term-1)";
        const string text = "`" + chip + "`\r\n```\r\n" + chip + "\r\n```\r\n    " + chip +
            "\r\n\\" + chip + "\r\n[ordinary](https://example.invalid)\r\n" +
            "[wrong](t3-context://v1/review-comment/review-1)\r\n";
        const string dropped = "![image](t3-context://v1/image/img-1)";
        var entry = Assert.Single(ComposerPromptHistory.NewestFirst([Turn("markup", text + dropped)]));
        Assert.Equal(text[..^2], entry.Text);
        var multilineCode = "`start\n" + chip + "\nend`";
        var quotedFence = "> ```\n> " + chip + "\n> ```";
        Assert.Equal(multilineCode, Assert.Single(ComposerPromptHistory.NewestFirst([Turn("inline", multilineCode)])).Text);
        Assert.Equal(quotedFence, Assert.Single(ComposerPromptHistory.NewestFirst([Turn("quote", quotedFence)])).Text);
    }

    private static ChatTurnRecord Turn(string id, string body, TurnExecutionInfo? execution = null) =>
        new(id, body, "assistant output", "Codex", "model", "", "", [], [], Execution: execution);
}
