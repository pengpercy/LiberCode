using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeWireProjectionTests
{
    [Theory]
    [InlineData(null, "fixture: No such file or directory", true)]
    [InlineData(2, "", true)]
    [InlineData(0, "logs/app.log:12: Error: ENOENT: no such file or directory", false)]
    [InlineData(null, "fixture completed", false)]
    public void CommandFailureProjectionPrefersExplicitExitCode(int? exitCode, string input, bool isFailure) =>
        Assert.Equal(isFailure, TimelineToolOutput.CommandIndicatesFailure(exitCode, input));

    [Fact]
    public void LocalToolSummaryRetainsOnlyTypedResultIdentityAndFailure()
    {
        const string source = """
            {"isError":true,"structuredContent":{"threadId":"child-thread","messageId":"message","text":"FIXTURE_BODY"},
             "content":[{"type":"text","text":"FIXTURE_BODY"}]}
            """;
        using var document = JsonDocument.Parse(source);
        var result = TimelineToolOutput.CompactThreadResult(document.RootElement);
        Assert.Equal(new TimelineToolOutput.ThreadResultMetadata("child-thread", "message", true), result);
        Assert.Equal("threadId: child-thread\nmessageId: message", result.Preview);
        Assert.DoesNotContain("FIXTURE_BODY", result.Preview, StringComparison.Ordinal);
        Assert.Equal(source, document.RootElement.GetRawText());
    }

    [Fact]
    public void LocalMetadataBudgetRejectsNestedMultibyteEnvelopeWithoutProducingPartialIds()
    {
        var narrow = JsonSerializer.SerializeToElement("{\"threadId\":\"fixture-id\",\"text\":\"fixture body\"}");
        var wide = JsonSerializer.SerializeToElement("{\"threadId\":\"fixture-id\",\"text\":\"" + new string('漢', 6_000) + "\"}");
        Assert.Equal("fixture-id", TimelineToolOutput.CompactThreadResult(narrow).ThreadId);
        Assert.Equal(default, TimelineToolOutput.CompactThreadResult(wide));
    }

    [Fact]
    public void ReasoningDisplayPreviewKeepsVisibleDetailIntactAndDoesNotSplitSentEmoji()
    {
        var prefix = new string('a', ReasoningActivityProjection.MaximumPreviewCharacters - 1);
        var detail = prefix + "👩‍💻" + new string('b', 100);
        var activity = new List<TurnActivityItem>();
        Assert.True(ReasoningActivityProjection.Apply(activity, "fixture", detail, replace: false,
            allowAnonymousContinuation: false, "00:00"));
        var visibleDetail = Assert.Single(activity);
        Assert.Equal(detail, visibleDetail.Detail);
        Assert.Equal(prefix, ReasoningActivityProjection.Preview(visibleDetail.Detail, "fallback"));
        Assert.Equal(detail, visibleDetail.Detail);

        const string shortDetail = "Short visible text.";
        Assert.Equal(shortDetail, ReasoningActivityProjection.Preview(shortDetail, "fallback"));
    }

    [Fact]
    public void HoverPreviewIsBoundedWithoutLosingTheUnderlyingRecordedResult()
    {
        var prefix = new string('a', NativeAgentResultPreview.MaximumDisplayCharacters - 2);
        var summary = prefix + "🇧🇩" + " fixture result";
        var task = new DelegatedTaskRecord("fixture", "parent", "child", "Local task",
            new("fixture", ProviderDriverKind.Codex, "model", ""), DelegationIsolation.Shared,
            null, DelegatedTaskState.Failed, summary, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(1));
        var preview = NativeAgentResultPreview.FromSummary(task.Summary);
        Assert.True(preview.IsOmitted);
        Assert.Equal(prefix + "…", preview.DisplayText);
        Assert.Equal(summary, task.Summary);
        Assert.Equal("Short result", NativeAgentResultPreview.FromSummary("Short result").DisplayText);
    }
}
