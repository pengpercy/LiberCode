using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpRegistryUsageLimitTests
{
    [Theory]
    [InlineData("mistral-vibe", """{"jsonrpc":"2.0","id":3,"error":{"code":-31001,"message":"rate limited"}}""", true)]
    [InlineData("mistral-vibe", """{"jsonrpc":"2.0","id":2,"error":{"code":-31001}}""", false)]
    [InlineData("mistral-vibe", """{"jsonrpc":"2.0","method":"_session/retrying","params":{"category":"rate_limited"}}""", false)]
    [InlineData("mistral-vibe", """{"jsonrpc":"2.0","id":3,"error":{"code":429}}""", false)]
    [InlineData("gemini-cli", """{"jsonrpc":"2.0","id":3,"error":{"code":-31001}}""", false)]
    public void RecognizesOnlyTheScopedMistralTerminalError(string agent, string json, bool recognized)
    {
        using var decoded = JsonDocument.Parse(json);
        var result = AcpRegistryUsageLimit.ReadPromptError(ProviderDriverKind.AcpRegistry, agent, decoded.RootElement);
        Assert.Equal(recognized, result is not null);
        Assert.Null(result?.ResetAt);
    }
}
