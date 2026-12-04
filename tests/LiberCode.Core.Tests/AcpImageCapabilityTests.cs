using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpImageCapabilityTests
{
    [Theory]
    [InlineData("", null)]
    [InlineData(""","agentCapabilities":{}""", null)]
    [InlineData(""","agentCapabilities":{"promptCapabilities":{}}""", null)]
    [InlineData(""","agentCapabilities":{"promptCapabilities":{"image":"true"}}""", null)]
    [InlineData(""","agentCapabilities":{"promptCapabilities":{"image":false}}""", false)]
    [InlineData(""","agentCapabilities":{"promptCapabilities":{"image":true}}""", true)]
    public async Task UnknownAndUnsupportedNeverSendImageWhileAdvertisedCapabilityCompletes(string evidence, bool? supportsImages)
    {
        var initializeResult = """{"protocolVersion":1""" + evidence + "}";
        using var json = JsonDocument.Parse(initializeResult);
        Assert.Equal(supportsImages, AcpClientDriver.ReadImageCapability(json.RootElement));
        if (OperatingSystem.IsWindows()) return;

        var folder = Directory.CreateTempSubdirectory("libercode-acp-image-capability-");
        try
        {
            var binary = Path.Combine(folder.FullName, "fixture-agent");
            await File.WriteAllTextAsync(binary, """
                #!/bin/sh
                IFS= read -r init || exit 2
                printf '%s\n' '__RESULT__'
                IFS= read -r session || exit 3
                printf '%s\n' "$session" > session.json
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"test-session"}}'
                IFS= read -r prompt || exit 4
                printf '%s\n' "$prompt" > prompt.json
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
                """.Replace("__RESULT__", """{"jsonrpc":"2.0","id":1,"result":""" + initializeResult + "}", StringComparison.Ordinal) + "\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var path = Path.Combine(folder.FullName, "image.png");
            await File.WriteAllBytesAsync(path, [0x89, 0x50, 0x4e, 0x47]);
            var request = new ProviderTurnRequest(folder.FullName, "Describe this image",
                new("fixture", ProviderDriverKind.AcpRegistry, "model", ""), RuntimeMode.Auto, InteractionMode.Default,
                new(binary, [], new Dictionary<string, string>()), Attachments: [new("image.png", "image/png", path)]);
            var events = new List<ProviderStreamEvent>();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await foreach (var item in new AcpClientDriver(ProviderDriverKind.AcpRegistry).ExecuteTurnAsync(request, deadline.Token))
                events.Add(item);

            var prompt = Path.Combine(folder.FullName, "prompt.json");
            if (supportsImages == true)
            {
                Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.Completed);
                Assert.DoesNotContain(events, item => item.Kind == ProviderStreamEventKind.Error);
                Assert.Contains("\"type\":\"image\"", await File.ReadAllTextAsync(prompt));
            }
            else
            {
                var error = Assert.Single(events);
                Assert.Equal(ProviderStreamEventKind.Error, error.Kind);
                Assert.Equal(supportsImages == false ? "此 ACP 智能体不接受图像附件。"
                    : "无法确认此 ACP 智能体是否支持图像附件，未发送消息。", error.Text);
                Assert.False(File.Exists(Path.Combine(folder.FullName, "session.json")));
                Assert.False(File.Exists(prompt));
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
