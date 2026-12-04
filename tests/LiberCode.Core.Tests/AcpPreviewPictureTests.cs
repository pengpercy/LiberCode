using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public class AcpPreviewPictureTests
{
    [Theory]
    [InlineData("supported", true)]
    [InlineData("absent", false)]
    [InlineData("boolean", false)]
    [InlineData("large", false)]
    [InlineData("file", false)]
    public async Task SendsOnlyExplicitlySupportedBoundedPictures(string scenario, bool sends)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-acp-preview-pictures-");
        try
        {
            var agent = Path.Combine(root.FullName, "agent");
            var capability = scenario switch
            {
                "absent" => """{"session":{}}""",
                "boolean" => """{"session":{"prompt":{"image":true}}}""",
                _ => """{"session":{"prompt":{"image":{}}}}"""
            };
            await File.WriteAllTextAsync(agent, """
                #!/bin/sh
                IFS= read -r initialize || exit 2
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":2,"info":{"name":"fixture","version":"1"},"capabilities":__CAPABILITY__}}'
                IFS= read -r session || exit 3
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session"}}'
                IFS= read -r prompt || exit 4
                printf '%s\n' "$prompt" > prompt.json
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"messageId":"input"}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"user_message","messageId":"input","content":[]}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"state_update","state":"running"}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"state_update","state":"idle"}}}'
                """.Replace("__CAPABILITY__", capability, StringComparison.Ordinal) + "\n");
            File.SetUnixFileMode(agent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var path = Path.Combine(root.FullName, "picture.png");
            var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
            if (scenario == "large")
            {
                using var large = File.Create(path);
                large.SetLength(8 * 1024 * 1024 + 1);
            }
            else await File.WriteAllBytesAsync(path, image);
            var request = new ProviderTurnRequest(root.FullName, "Describe the image",
                new("fixture", ProviderDriverKind.AcpRegistry, "default", ""), RuntimeMode.FullAccess, InteractionMode.Default,
                new(agent, [], new Dictionary<string, string>()), new(AcpV2Preview: true),
                Attachments: [new("picture.png", scenario == "file" ? "application/pdf" : "image/png", path)]);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var events = new List<ProviderStreamEvent>();
            await foreach (var item in new AcpClientDriver(ProviderDriverKind.AcpRegistry).ExecuteTurnAsync(request, deadline.Token))
                events.Add(item);

            var prompt = Path.Combine(root.FullName, "prompt.json");
            Assert.Equal(sends, File.Exists(prompt));
            Assert.Equal(sends ? ProviderStreamEventKind.Completed : ProviderStreamEventKind.Error, events[^1].Kind);
            if (!sends) return;

            using var input = JsonDocument.Parse(await File.ReadAllTextAsync(prompt));
            var blocks = input.RootElement.GetProperty("params").GetProperty("prompt");
            Assert.Equal(2, blocks.GetArrayLength());
            Assert.Equal("Describe the image", blocks[0].GetProperty("text").GetString());
            Assert.Equal("image", blocks[1].GetProperty("type").GetString());
            Assert.Equal("image/png", blocks[1].GetProperty("mimeType").GetString());
            Assert.Equal(image, blocks[1].GetProperty("data").GetBytesFromBase64());
            Assert.False(blocks[1].TryGetProperty("uri", out _));
        }
        finally { root.Delete(recursive: true); }
    }
}
