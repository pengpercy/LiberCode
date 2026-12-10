using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativePiThinkingArgumentsTests
{
    // Frozen packages/provider-pi/src/server/textGeneration.test.ts:162.
    // The native chat route prepares launch arguments; no Pi process or prompt is used.
    [Theory]
    [InlineData("off", "off")]
    [InlineData("", null)]
    public void ExplicitOffAndUnspecifiedThinkingRemainDistinct(string thinking, string? expected)
    {
        var build = typeof(ProviderSetup).GetMethod("PiTurnArguments", BindingFlags.Static | BindingFlags.NonPublic)!;
        var selection = new ModelSelection("fixture", ProviderDriverKind.Pi, "demo/demo-model", thinking);
        var arguments = Assert.IsType<string[]>(build.Invoke(null, [Array.Empty<string>(), selection, null]));

        var model = Array.IndexOf(arguments, "--model");
        Assert.True(model >= 0);
        Assert.Equal("demo/demo-model", arguments[model + 1]);
        var effort = Array.IndexOf(arguments, "--thinking");
        if (expected is null)
            Assert.Equal(-1, effort);
        else
        {
            Assert.True(effort >= 0);
            Assert.Equal(expected, arguments[effort + 1]);
        }
    }
}
