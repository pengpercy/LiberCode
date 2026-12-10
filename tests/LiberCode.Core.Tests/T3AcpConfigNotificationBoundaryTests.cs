using System.Reflection;
using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpConfigNotificationBoundaryTests
{
    [Theory]
    [InlineData("fixture", "session/update", "config_option_update", true)]
    [InlineData("child", "session/update", "config_option_update", false)]
    [InlineData("fixture", "session/update", "state_update", false)]
    [InlineData("fixture", "unrelated", "config_option_update", false)]
    public void OnlyRootConfigNotificationsCarryTheNativeOptionMetadata(
        string session, string method, string kind, bool expected)
    {
        var frame = JsonSerializer.SerializeToElement(new
        {
            method,
            @params = new
            {
                sessionId = session,
                update = new
                {
                    sessionUpdate = kind,
                    configOptions = new[] { new { category = "model", currentValue = "fixture-model" } }
                }
            }
        });
        var decode = typeof(AcpClientDriver).GetMethod("ReadAcpConfigUpdate", BindingFlags.NonPublic | BindingFlags.Static)!;
        var update = Assert.IsType<JsonElement>(decode.Invoke(null, [frame, "fixture"]));
        Assert.Equal(expected, update.ValueKind == JsonValueKind.Object);
        if (expected)
            Assert.Equal("fixture-model", update.GetProperty("configOptions")[0].GetProperty("currentValue").GetString());
    }
}
