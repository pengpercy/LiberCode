using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class UserMessagePresentationTests
{
    [Theory]
    [InlineData("\n   Review finished\r\nprivate details", "Review finished")]
    [InlineData("Summary\u2028private details", "Summary")]
    [InlineData("[review](https://example.invalid)\nmore", "review")]
    [InlineData("\n  \t", "")]
    public void SenderHeaderIncludesOnlyTheFirstNonblankLine(string text, string expected) =>
        Assert.Equal(expected, UserMessagePresentation.FirstLinePreview(text));

    [Fact]
    public void SenderHeaderBoundsTheFirstLineWithoutSplittingAnEmoji()
    {
        var prefix = new string('a', 179);
        Assert.Equal(prefix + "…", UserMessagePresentation.FirstLinePreview(prefix + "💡 more"));
    }

    [Fact]
    public void UserSubmissionTimeSurvivesSerializationSeparatelyFromCompletionTime()
    {
        var sent = new DateTimeOffset(2026, 12, 5, 14, 28, 20, TimeSpan.FromHours(8));
        var selection = new ModelSelection("codex", ProviderDriverKind.Codex, "model", "default");
        var record = new ChatTurnRecord("turn:timestamp", "Prompt", "Answer", "Codex", "model", "",
            "14:42", [], [], Execution: new(selection, null, null, UserMessageAt: sent));
        var json = JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ChatTurnRecord);
        var restored = Assert.IsType<ChatTurnRecord>(JsonSerializer.Deserialize(json, LiberCodeJsonContext.Default.ChatTurnRecord));
        Assert.Equal(sent, restored.Execution?.UserMessageAt);
        Assert.Equal("14:42", restored.Timestamp);
    }


    [Theory]
    [InlineData("普通单行", "普通单行")]
    [InlineData("  indented text  ", "  indented text  ")]
    [InlineData("first\n\n  second\n", "first\n\n  second")]
    [InlineData("/review\r\n\r\n  detail \t\r\n \t\r\n", "/review\r\n\r\n  detail \t")]
    [InlineData("\n  💬\r", "\n  💬")]
    [InlineData("text\u2028 \u2029", "text")]
    [InlineData("\r\n \t\n", "")]
    [InlineData(" \t\r\n \t", "")]
    public void BubbleOnlyRemovesBlankEndingLines(string original, string expected) =>
        Assert.Equal(expected, UserMessagePresentation.WithoutTrailingBlankLines(original));

    [Fact]
    public void SlashCommandSubmissionStillPreservesTheExactOriginal()
    {
        const string original = "/review\r\n\r\n  detail\r\n  ";
        Assert.Equal("/review\r\n\r\n  detail", UserMessagePresentation.WithoutTrailingBlankLines(original));
        Assert.Equal(original, ComposerSlashCommands.TextForSubmission(original));
    }
}
