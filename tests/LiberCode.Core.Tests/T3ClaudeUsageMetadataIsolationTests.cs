using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ClaudeUsageMetadataIsolationTests
{
    [Fact]
    public void MeteringIgnoresUsageShapedContentUnlessItIsTheResultUsageProperty()
    {
        using var nested = JsonDocument.Parse("""
            {"type":"result","subtype":"success",
             "result":"{\"usage\":{\"input_tokens\":999}}",
             "toolOutput":{"usage":{"input_tokens":999,"output_tokens":998}},
             "message":{"content":[{"usage":{"input_tokens":997}}]}}
            """);
        var unknown = ClaudeTokenAccounting.Report(nested.RootElement, false, true, false);
        Assert.Equal(ClaudeUsageStatus.Unavailable, unknown.Status);
        Assert.Null(unknown.InputTokens);

        using var measured = JsonDocument.Parse("""
            {"type":"result","subtype":"success","usage":{"input_tokens":4,"output_tokens":2},
             "toolOutput":{"usage":{"input_tokens":999,"output_tokens":998}}}
            """);
        var known = ClaudeTokenAccounting.Report(measured.RootElement, false, true, false);
        Assert.Equal(ClaudeUsageStatus.Complete, known.Status);
        Assert.Equal(4L, known.InputTokens);
        Assert.Equal(2L, known.OutputTokens);
    }
}
