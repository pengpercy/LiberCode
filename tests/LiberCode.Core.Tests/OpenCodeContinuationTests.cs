using System.Net;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class OpenCodeContinuationTests
{
    [Theory]
    [InlineData("exact")]
    [InlineData("missing")]
    [InlineData("different")]
    [InlineData("wrong-workspace")]
    public async Task UsesOnlyTheVerifiedExistingSessionWithoutSilentReplacement(string outcome)
    {
        var directory = Path.GetTempPath();
        using var fixture = new OpenCodeSessionFixture(directory, outcome);
        using var client = new HttpClient(fixture);
        var request = new ProviderTurnRequest(directory, "latest prompt only",
            new("fixture", ProviderDriverKind.OpenCode, "fixture/model", ""), RuntimeMode.Auto, InteractionMode.Default,
            Configuration: new(ServerUrl: "https://offline.invalid"), ResumeSessionId: "ses-original");
        var observed = OpenCodeServerTurn.ExecuteAsync(request, default, client);
        if (outcome != "exact")
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () => { await foreach (var _ in observed) { } });
            Assert.Equal(["GET /session/ses-original"], fixture.Requests);
            return;
        }

        var events = new List<ProviderStreamEvent>();
        await foreach (var evt in observed) events.Add(evt);
        Assert.Equal("ses-original", Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.SessionIdentity).Text);
        Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
        Assert.Equal(["GET /session/ses-original", "GET /event", "POST /session/ses-original/message"], fixture.Requests);
        Assert.Contains("latest prompt only", fixture.Prompt);
    }

    private sealed class OpenCodeSessionFixture(string directory, string outcome) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public string Prompt { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(request.Method + " " + path);
            if (path == "/event")
                return new(HttpStatusCode.OK) { Content = new StringContent("", Encoding.UTF8, "text/event-stream") };
            if (request.Method == HttpMethod.Get)
            {
                if (outcome == "missing") return new(HttpStatusCode.NotFound);
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
                {
                    id = outcome == "different" ? "ses-different" : "ses-original",
                    directory = outcome == "wrong-workspace" ? Path.Combine(directory, "other") : directory
                })) };
            }
            Prompt = await request.Content!.ReadAsStringAsync(ct);
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"parts":[{"type":"text","text":"done"}]}""") };
        }
    }
}
