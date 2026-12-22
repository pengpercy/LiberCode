using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpUnsupportedOwnedFormTests
{
    [Theory]
    [InlineData("unsupported", "decline", false)]
    [InlineData("supported-dismissed", "cancel", true)]
    [InlineData("foreign", "cancel", false)]
    public async Task OnlyAnOwnedUnsupportedFormIsDeclinedWithoutAsking(string scenario, string expectedAction, bool shouldAsk)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-acp-unsupported-owned-form-");
        try
        {
            var fixture = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fixture-agent"), """
                #!/usr/bin/env python3
                import json
                import os
                import select
                import sys

                def read():
                    data = bytearray()
                    while byte := os.read(0, 1):
                        if byte == b'\n':
                            return json.loads(data)
                        data.extend(byte)
                    raise RuntimeError("missing protocol frame")

                def emit(value):
                    print(json.dumps(value), flush=True)

                init = read()
                assert init["method"] == "initialize"
                assert "form" in init["params"]["clientCapabilities"]["elicitation"]
                emit({"jsonrpc":"2.0","id":init["id"],"result":{"protocolVersion":1}})

                session = read()
                assert session["method"] == "session/new"
                emit({"jsonrpc":"2.0","id":session["id"],"result":{"sessionId":"owned-session"}})

                prompt = read()
                assert prompt["method"] == "session/prompt"
                scenario = os.environ["FIXTURE_FORM_SCENARIO"]
                fields = {"color":{"type":"string","enum":["red"]}}
                if scenario != "supported-dismissed":
                    fields["files"] = {"type":"array","items":{"type":"_upload"}}
                form = {"jsonrpc":"2.0","id":"form-1","method":"elicitation/create","params":{
                    "mode":"form","sessionId":"other-session" if scenario == "foreign" else "owned-session",
                    "message":"Choose a color","requestedSchema":{"type":"object","properties":fields}}}
                emit(form)
                emit(form)
                reply = read()
                # A duplicate RPC request must not result in a second response.
                assert not select.select([sys.stdin], [], [], 0.15)[0]
                emit({"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"owned-session","update":{
                    "sessionUpdate":"agent_message_chunk","content":{"type":"text","text":json.dumps(reply)}}}})
                emit({"jsonrpc":"2.0","id":prompt["id"],"result":{"stopReason":"end_turn"}})
                """ + "\n");
            var nonexistentAttachments = Path.Combine(root.FullName, "attachments-not-needed");
            var request = new ProviderTurnRequest(root.FullName, "Synthetic form metadata only.",
                new("fixture", ProviderDriverKind.OpenCode, "default", ""), RuntimeMode.Auto, InteractionMode.Default,
                new(fixture, [], new Dictionary<string, string> { ["FIXTURE_FORM_SCENARIO"] = scenario }));
            Assert.True(OpenCodeDriver.UsesOwnedServer(request.Launch, request.Configuration, request.RuntimeMode,
                request.InteractionMode, request.IsDelegated));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var captured = new List<ProviderStreamEvent>();
                await foreach (var item in new AcpClientDriver(ProviderDriverKind.OpenCode, "OpenCode", "opencode")
                    .ExecuteOpenCodeFormsTurnAsync(request, nonexistentAttachments, timeout.Token))
                {
                    captured.Add(item);
                    if (item.Kind != ProviderStreamEventKind.UserQuestionRequired) continue;
                    Assert.True(shouldAsk, "Unsupported schema must not reach the user.");
                    Assert.True(Assert.IsType<ProviderUserQuestion>(item.UserQuestion).TryCancel());
                }
                return captured;
            });

            Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
            Assert.DoesNotContain(events, item => item.Kind == ProviderStreamEventKind.Error || item.Approval is not null);
            Assert.Equal(shouldAsk ? 1 : 0, events.Count(item => item.Kind == ProviderStreamEventKind.UserQuestionRequired));
            var observed = Assert.Single(events, item => item.Kind == ProviderStreamEventKind.TextDelta);
            using var wire = JsonDocument.Parse(observed.Text);
            Assert.Equal("form-1", wire.RootElement.GetProperty("id").GetString());
            var result = wire.RootElement.GetProperty("result");
            Assert.Equal("action", Assert.Single(result.EnumerateObject()).Name);
            Assert.Equal(expectedAction, result.GetProperty("action").GetString());
            Assert.False(Directory.Exists(nonexistentAttachments));
        }
        finally { root.Delete(recursive: true); }
    }
}
