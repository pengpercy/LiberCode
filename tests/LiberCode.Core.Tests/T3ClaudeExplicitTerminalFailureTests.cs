using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ClaudeExplicitTerminalFailureTests
{
    [Theory]
    [InlineData("api_error", null)]
    [InlineData(null, 529)]
    [InlineData("api_error", 401)]
    public void SuccessShapedApiFailureProducesOnlySafeErrorText(string? reason, int? status)
    {
        const string diagnostic = "Provider failure details.";
        var json = JsonSerializer.Serialize(new
        {
            type = "result", subtype = "success", is_error = false, terminal_reason = reason,
            api_error_status = status, result = diagnostic,
        });

        var parsed = Assert.IsType<ProviderStreamEvent>(ClaudeCliDriver.ParseClaudeNdjsonLine(json));
        Assert.Equal(ProviderStreamEventKind.Error, parsed.Kind);
        Assert.Equal("Claude API 请求失败。", parsed.Text);
        Assert.DoesNotContain(diagnostic, parsed.Text, StringComparison.Ordinal);
        Assert.Null(parsed.UsageLimit);
    }

    [Theory]
    [InlineData(null, 200)]
    [InlineData(null, null)]
    public void SuccessfulResultIsNotConvertedToAnApiFailure(string? reason, int? status)
    {
        var json = JsonSerializer.Serialize(new
        {
            type = "result", subtype = "success", is_error = false, terminal_reason = reason,
            api_error_status = status, result = "Synthetic reply.",
        });

        var parsed = Assert.IsType<ProviderStreamEvent>(ClaudeCliDriver.ParseClaudeNdjsonLine(json));
        Assert.Equal(ProviderStreamEventKind.Completed, parsed.Kind);
        Assert.Equal("Synthetic reply.", parsed.Text);
    }

    [Fact]
    public void Explicit429StillProducesTypedQuotaEvidenceInTheExistingClassifier()
    {
        using var frame = JsonDocument.Parse("""
            {"type":"result","subtype":"success","is_error":false,"terminal_reason":"api_error","api_error_status":429}
            """);
        var parsed = Assert.IsType<ProviderStreamEvent>(new ClaudeUsageLimit()
            .Terminal(frame.RootElement, DateTimeOffset.UnixEpoch));
        Assert.Equal(ProviderStreamEventKind.Error, parsed.Kind);
        Assert.NotNull(parsed.UsageLimit);
    }
}
