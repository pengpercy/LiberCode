using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeNativeTitleSyncTests
{
    [Theory]
    [InlineData("same", "allow")]
    [InlineData("same", "expires")]
    [InlineData("foreign", "allow")]
    [InlineData("same", "deny")]
    public async Task OnlyCurrentAuthorizationAndExactAcknowledgementChangeTheNativeTitleReceipt(
        string acknowledgement, string authorization)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3")) return;
        const string native = "70cd36ea-804c-4d12-aaa1-cee2312067e8";
        var root = Directory.CreateTempSubdirectory("libercode-title-ack-");
        try
        {
            var fake = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "claude-title-fixture"), """
                #!/usr/bin/python3
                import json, os, pathlib, sys
                native = '70cd36ea-804c-4d12-aaa1-cee2312067e8'
                assert sys.argv[sys.argv.index('--resume')+1] == native
                for line in sys.stdin:
                    event = json.loads(line)
                    kind = event.get('type')
                    request_id = event.get('request_id')
                    subtype = event.get('request', {}).get('subtype')
                    def emit(**frame):
                        print(json.dumps(frame), flush=True)
                    def ack(source):
                        emit(type='control_response', session_id=source,
                             response={'subtype':'success','request_id':request_id,'response':{}})
                    if request_id == 'libercode-initialize':
                        emit(type='system', subtype='init', session_id=native)
                        ack(native)
                    elif subtype == 'rename_session':
                        pathlib.Path('request.json').write_text(line)
                        ack('other-session' if os.environ['FIXTURE_TITLE_ACK'] == 'foreign' else native)
                    elif kind == 'user':
                        pathlib.Path('message.json').write_text(line)
                        emit(type='result', session_id=native, subtype='success', is_error=False, result='fixture')
                        break
                """);
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var model = new ModelSelection("fixture", ProviderDriverKind.Claude, "fixture-model", "");
            var checks = 0;
            var authorize = authorization == "allow";
            bool StillOwns() => authorization switch
            {
                "allow" => true,
                "expires" => Interlocked.Increment(ref checks) == 1,
                _ => false
            };
            var request = new ProviderTurnRequest(root.FullName, "explicit ordinary prompt", model,
                RuntimeMode.ApprovalRequired, InteractionMode.Default,
                new(fake, [], new Dictionary<string, string> { ["FIXTURE_TITLE_ACK"] = acknowledgement, ["CLAUDE_CONFIG_DIR"] = root.FullName }),
                new ProviderConfiguration(BinaryPath: fake, HomePath: root.FullName),
                ResumeSessionId: native, ConversationOwnerId: "fixture-owner")
            {
                ClaudeTitleSync = new("Changed title", "Current title", native, StillOwns)
            };
            using var driver = new ClaudeCliDriver();
            var responses = await ExecutableFixture.RunAsync(async () =>
            {
                var events = new List<ProviderStreamEvent>();
                await foreach (var item in driver.ExecuteTurnAsync(request, budget.Token)) events.Add(item);
                return events;
            });
            var result = Assert.Single(responses, item => item.Kind == ProviderStreamEventKind.Completed);
            Assert.Equal(new ClaudeNativeTitleSyncReceipt(native, acknowledgement == "same" && authorize
                ? "Changed title" : "Current title"), result.ClaudeTitleSync);
            Assert.True(File.Exists(Path.Combine(root.FullName, "message.json")));
            var renamed = Path.Combine(root.FullName, "request.json");
            Assert.Equal(authorize, File.Exists(renamed));
            if (authorization == "expires") Assert.Equal(2, checks);
            if (authorize)
            {
                using var json = JsonDocument.Parse(await File.ReadAllTextAsync(renamed, budget.Token));
                var actual = json.RootElement.GetProperty("request");
                Assert.Equal("Changed title", actual.GetProperty("title").GetString());
                Assert.Equal("host", actual.GetProperty("source").GetString());
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
