using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderRequestSizeFailureTests
{
    [Theory]
    [InlineData("413 <html>\n<head><title>413 Request Entity Too Large</title></head>\n<body>gateway</body>\n</html>")]
    [InlineData("unexpected status 413 Payload Too Large: request body exceeds the limit")]
    [InlineData("API Error: 413 {\"type\":\"error\",\"error\":{\"type\":\"request_too_large\"}}")]
    public void ClassifiesFrozenTerminalProviderSizeRefusals(string message) =>
        Assert.True(ProviderRequestSizeFailure.IsOversized(message));

    [Theory]
    [InlineData("Request too large for gpt-4o on tokens per min (TPM): Limit 30000, Requested 41300.")]
    [InlineData("Rate limited after 413 requests.")]
    [InlineData("Tool result content too large to return.")]
    [InlineData("Process finished with exit 413.")]
    [InlineData("Tool result Content Too Large to return.")]
    public void LeavesTokenRateAndToolFailuresUnchanged(string message) =>
        Assert.False(ProviderRequestSizeFailure.IsOversized(message));
}
