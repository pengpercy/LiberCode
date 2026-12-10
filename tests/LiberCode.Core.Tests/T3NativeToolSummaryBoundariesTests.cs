using System.Text.Json;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeToolSummaryBoundariesTests
{
    [Theory]
    [InlineData("""{"threadId":"success","messageId":"ok"}""", "success", "ok", false)]
    [InlineData("""{"isError":true,"structuredContent":{"threadId":"failed"}}""", "failed", null, true)]
    [InlineData("""[{"type":"text","text":"{\"_tag\":\"OrchestratorMcpFailure\"}"}]""", null, null, true)]
    public void BoundedRecordedResultsDistinguishTransportCompletionFromTypedFailure(
        string result, string? threadId, string? messageId, bool failed)
    {
        using var json = JsonDocument.Parse(result);
        Assert.Equal(new TimelineToolOutput.ThreadResultMetadata(threadId, messageId, failed),
            TimelineToolOutput.CompactThreadResult(json.RootElement));
    }

    [Theory]
    [InlineData("""{"taskId":"task-1","status":"failed","summary":"command not found"}""", null, null)]
    [InlineData("""{"threadId":"thread-1","timedOut":true}""", "thread-1", "threadId: thread-1")]
    [InlineData("""{"isError":false,"structuredContent":{"taskId":"task-1","status":"failed","summary":"command not found"}}""",
        null, null)]
    public void RecordedChildStateOrTimeoutIsNotAnOuterOrchestrationFailure(
        string result, string? expectedThread, string? preview)
    {
        using var json = JsonDocument.Parse(result);
        var projected = TimelineToolOutput.CompactThreadResult(json.RootElement);
        Assert.Equal(expectedThread, projected.ThreadId);
        Assert.Null(projected.MessageId);
        Assert.False(projected.Failed);
        Assert.Equal(preview, projected.Preview);
    }
}
