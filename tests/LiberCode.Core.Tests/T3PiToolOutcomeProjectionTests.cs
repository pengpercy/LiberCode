using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3PiToolOutcomeProjectionTests
{
    [Theory]
    [InlineData("bash", "false", """{"structuredContent":{"exit_code":0},"details":{"exitCode":99}}""", false)]
    [InlineData("powershell", "true", """{"structuredContent":{"exit_code":2},"details":{"exitCode":99}}""", true)]
    [InlineData("bash", "false", """{"details":{"exitCode":1}}""", true)]
    [InlineData("powershell", "false", """{"structuredContent":{"exit_code":2},"details":{"exitCode":0}}""", true)]
    [InlineData("read", "true", """{}""", true)]
    [InlineData("read", "false", """{"details":{"exitCode":9}}""", false)]
    [InlineData("bash", "\"true\"", """{"details":{"exitCode":"9"}}""", false)]
    public void OnlyTypedEndMetadataAffectsThePassiveFailureBadge(string tool, string failure, string result, bool expected)
    {
        using var end = JsonDocument.Parse($$"""{"type":"tool_execution_end","toolName":"{{tool}}","isError":{{failure}},"result":{{result}}}""");
        Assert.Equal(expected, ProviderSetup.PiToolFailed(end.RootElement));
        using var start = JsonDocument.Parse("""{"type":"tool_execution_start","isError":true}""");
        Assert.False(ProviderSetup.PiToolFailed(start.RootElement));
    }
}
