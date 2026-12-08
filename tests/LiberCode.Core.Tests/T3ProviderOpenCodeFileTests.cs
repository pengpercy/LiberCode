using System.Net;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ProviderOpenCodeFileTests
{
    // T3 15a3ce8 packages/provider-opencode/src/server/OpenCodeRuntime.cliParsers.test.ts:
    // "sends supported images, text, and PDFs natively and skips what models reject"
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlySupportedBoundedAttachmentsEnterTheActualMessageRequest(bool owned)
    {
        var tmp = Directory.CreateTempSubdirectory("libercode-t3-opencode-file-");
        try
        {
            var files = new List<MessageAttachment>();
            await Add("report.pdf", "application/pdf", "%PDF-1.7"u8.ToArray());
            await Add("notes.txt", "text/plain", "text"u8.ToArray());
            await Add("image.png", "image/png", [137, 80, 78, 71, 13, 10, 26, 10]);
            await Add("archive.zip", "application/zip", []);
            await Add("page.html", "text/html", []);
            await Add("readme.md", "text/markdown", []);
            await Add("binary", "application/octet-stream", []);
            await Add("bitmap.bmp", "image/bmp", []);
            await Add("vector.svg", "image/svg+xml", []);
            await Add("large.pdf", "application/pdf", []);
            using (var sparse = File.OpenWrite(files[^1].FilePath)) sparse.SetLength(21 * 1024 * 1024);
            await Add("mislabeled.png", "image/png", "GIF89a"u8.ToArray());

            using var fixture = new Fixture(tmp.FullName);
            using var http = new HttpClient(fixture);
            var request = new ProviderTurnRequest(tmp.FullName, "Local test",
                new("fixture", ProviderDriverKind.OpenCode, "fixture/model", ""), RuntimeMode.Auto, InteractionMode.Default,
                Configuration: new(ServerUrl: owned ? "http://127.0.0.1:1" : "https://offline.invalid"), Attachments: files);
            var frames = new List<ProviderStreamEvent>();
            await foreach (var frame in OpenCodeServerTurn.ExecuteAsync(request, default, http, requireSessionDirectory: owned))
                frames.Add(frame);
            Assert.Equal(ProviderStreamEventKind.Completed, frames[^1].Kind);
            using var posted = JsonDocument.Parse(Assert.IsType<string>(fixture.PostedMessage));
            var parts = posted.RootElement.GetProperty("parts").EnumerateArray().ToArray();
            Assert.Equal(["application/pdf", "text/plain", "image/png", "image/gif"],
                parts.Skip(1).Select(part => part.GetProperty("mime").GetString()));
            Assert.Equal(["report.pdf", "notes.txt", "image.png", "mislabeled.png"],
                parts.Skip(1).Select(part => part.GetProperty("filename").GetString()));
            Assert.StartsWith("data:image/gif;base64,", parts[^1].GetProperty("url").GetString());
            var prompt = parts[0].GetProperty("text").GetString()!;
            if (owned)
            {
                Assert.Contains("large.pdf", prompt);
                Assert.Contains("archive.zip", prompt);
                Assert.DoesNotContain("image.png", prompt);
            }
            else Assert.Equal("Local test", prompt); // Do not send local filesystem paths to an external server.

            async Task Add(string name, string mime, byte[] bytes)
            {
                var path = Path.Combine(tmp.FullName, "snapshot-" + name);
                await File.WriteAllBytesAsync(path, bytes);
                files.Add(new(name, mime, path));
            }
        }
        finally { tmp.Delete(recursive: true); }
    }

    private sealed class Fixture(string directory) : HttpMessageHandler
    {
        public string? PostedMessage { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            return request.RequestUri!.AbsolutePath switch
            {
                "/session" => Json(JsonSerializer.Serialize(new { id = "fixture-session", directory })),
                "/event" => new(HttpStatusCode.OK) { Content = new StringContent("", Encoding.UTF8, "text/event-stream") },
                "/session/fixture-session/message" => await Post(),
                _ => throw new InvalidOperationException("Unexpected test endpoint")
            };

            async Task<HttpResponseMessage> Post()
            {
                PostedMessage = await request.Content!.ReadAsStringAsync(ct);
                return Json("""{"parts":[{"type":"text","text":"done"}]}""");
            }
        }

        private static HttpResponseMessage Json(string content) =>
            new(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "application/json") };
    }
}
