using System.Diagnostics;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class OpenCodeOwnedServerTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-opencode-owned-");

    [Fact]
    public async Task RouterStartsAuthenticatedLoopbackAndResumesOnlyTheExactWorkspaceAndAccount()
    {
        if (OperatingSystem.IsWindows()) return;
        var original = await BuildRequest();
        using var driverRouter = new ProviderRouter();
        var driver = Assert.IsType<OpenCodeDriver>(driverRouter.Resolve(ProviderDriverKind.OpenCode));
        var first = await Collect(driver, original);
        var anchor = Assert.Single(first, e => e.Kind == ProviderStreamEventKind.SessionIdentity).Text;
        Assert.StartsWith("ocm_", anchor);
        Assert.EndsWith("_ses_native", anchor);
        Assert.Equal("done", Assert.Single(first, e => e.Kind == ProviderStreamEventKind.TextDelta).Text);
        Assert.Single(first, e => e.Kind == ProviderStreamEventKind.Completed);
        var second = await Collect(driver, original with { ResumeSessionId = anchor, Prompt = "only the second prompt" });
        Assert.Equal(anchor, Assert.Single(second, e => e.Kind == ProviderStreamEventKind.SessionIdentity).Text);
        Assert.DoesNotContain(second, e => e.Kind == ProviderStreamEventKind.StartupPhase);
        var start = Assert.Single(File.ReadAllLines(Path.Combine(_root.FullName, "starts")));
        var pieces = start.Split('|');
        Assert.Equal("127.0.0.1", pieces[1]);
        Assert.Equal("http://127.0.0.1:1", pieces[2]); // Provider-side upstream proxy remains intact.
        var processId = int.Parse(pieces[0]);
        Assert.True(IsRunning(processId));

        var alternate = Directory.CreateDirectory(Path.Combine(_root.FullName, "alternate"));
        var changedAccount = original.Launch! with { Environment = new Dictionary<string, string>(original.Launch!.Environment)
            { ["OPENAI_API_KEY"] = "different-fixture-identity" } };
        foreach (var moved in new[]
        {
            original with { WorkingDirectory = alternate.FullName },
            original with { Launch = changedAccount },
            original with { Selection = original.Selection with { InstanceId = "other-instance" } },
            original with { Configuration = new(ServerUrl: "http://127.0.0.1:1") },
            original with { InteractionMode = InteractionMode.Plan }
        })
            await Assert.ThrowsAsync<InvalidOperationException>(() => Collect(driver, moved with { ResumeSessionId = anchor }));

        var appData = Directory.CreateDirectory(Path.Combine(_root.FullName, "state", "opencode"));
        await File.WriteAllTextAsync(Path.Combine(appData.FullName, "auth.json"), "{}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Collect(driver, original with { ResumeSessionId = anchor }));

        Assert.Empty(Directory.GetFiles(alternate.FullName));
        Assert.Single(File.ReadAllLines(Path.Combine(_root.FullName, "starts")));
        var requests = File.ReadAllLines(Path.Combine(_root.FullName, "requests"));
        Assert.Single(requests, line => line == "POST /session");
        Assert.Contains("GET /session/ses_native", requests);
        Assert.All(requests.Where(line => line.StartsWith("POST /session/ses_native/", StringComparison.Ordinal)),
            line => Assert.Equal("POST /session/ses_native/message", line));
        Assert.Equal(new[] { "only the first prompt", "only the second prompt" },
            File.ReadAllLines(Path.Combine(_root.FullName, "prompts")).Select(line =>
            {
                using var json = JsonDocument.Parse(line);
                return json.RootElement.GetProperty("parts")[0].GetProperty("text").GetString();
            }));
        driverRouter.Dispose();
        await AwaitExit(processId);
    }

    [Theory]
    [InlineData("unsafe-auth")]
    [InlineData("foreign")]
    [InlineData("no-ready")]
    public async Task IncompatibleOrUnownedNativeTransportNeverReceivesAPrompt(string scenario)
    {
        if (OperatingSystem.IsWindows()) return;
        using var driver = new OpenCodeDriver(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10));
        var request = await BuildRequest(scenario);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Collect(driver, request));
        Assert.False(File.Exists(Path.Combine(_root.FullName, "prompts")));
        var started = Assert.Single(File.ReadAllLines(Path.Combine(_root.FullName, "starts")));
        await AwaitExit(int.Parse(started.Split('|')[0]));
    }

    [Fact]
    public async Task VerifiedV2CanUseOldAcpForFreshTurnButNeverForManagedResume()
    {
        if (OperatingSystem.IsWindows()) return;
        using var driver = new OpenCodeDriver(TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(120));
        var request = await BuildRequest();
        var first = await Collect(driver, request);
        var anchor = Assert.Single(first, e => e.Kind == ProviderStreamEventKind.SessionIdentity).Text;
        await AwaitExit(int.Parse(Assert.Single(File.ReadAllLines(Path.Combine(_root.FullName, "starts"))).Split('|')[0]));
        await File.WriteAllTextAsync(Path.Combine(_root.FullName, "switch-api"), "");
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Collect(driver, request with { ResumeSessionId = anchor }));
        Assert.False(File.Exists(Path.Combine(_root.FullName, "acp-prompts")));
        var fresh = await Collect(driver, request with { Prompt = "fresh v2 through acp" });
        Assert.DoesNotContain(fresh, e => e.Kind == ProviderStreamEventKind.SessionIdentity);
        Assert.Contains(fresh, e => e.Kind == ProviderStreamEventKind.PermissionNotice && e.Text.Contains("ACP"));
        Assert.Contains(fresh, e => e.Kind == ProviderStreamEventKind.Completed);
        Assert.Single(File.ReadAllLines(Path.Combine(_root.FullName, "prompts")));
        Assert.Contains("fresh v2 through acp", Assert.Single(File.ReadAllLines(Path.Combine(_root.FullName, "acp-prompts"))));
    }

    [Fact]
    public async Task AnExpiredNativeServerMayReloadTheSameDurableSessionButNeverCreatesAReplacement()
    {
        if (OperatingSystem.IsWindows()) return;
        using var driver = new OpenCodeDriver(TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(140));
        var request = await BuildRequest();
        var first = await Collect(driver, request);
        var anchor = Assert.Single(first, e => e.Kind == ProviderStreamEventKind.SessionIdentity).Text;
        await AwaitExit(int.Parse(Assert.Single(File.ReadAllLines(Path.Combine(_root.FullName, "starts"))).Split('|')[0]));
        var second = await Collect(driver, request with { ResumeSessionId = anchor, Prompt = "after child expiration" });
        Assert.Equal(anchor, Assert.Single(second, e => e.Kind == ProviderStreamEventKind.SessionIdentity).Text);
        Assert.Equal(2, File.ReadAllLines(Path.Combine(_root.FullName, "starts")).Length);
        Assert.Single(File.ReadAllLines(Path.Combine(_root.FullName, "requests")), line => line == "POST /session");
        await AwaitExit(int.Parse(File.ReadAllLines(Path.Combine(_root.FullName, "starts"))[^1].Split('|')[0]));
        File.Delete(Path.Combine(_root.FullName, "native-session"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Collect(driver, request with { ResumeSessionId = anchor }));
        Assert.Single(File.ReadAllLines(Path.Combine(_root.FullName, "requests")), line => line == "POST /session");
        Assert.Equal(2, File.ReadAllLines(Path.Combine(_root.FullName, "prompts")).Length);
    }

    private static async Task<List<ProviderStreamEvent>> Collect(OpenCodeDriver driver, ProviderTurnRequest request)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var events = new List<ProviderStreamEvent>();
        await ExecutableFixture.RunAsync(async () =>
        {
            await foreach (var evt in driver.ExecuteTurnAsync(request, deadline.Token)) events.Add(evt);
        });
        return events;
    }

    private async Task<ProviderTurnRequest> BuildRequest(string scenario = "normal")
    {
        var executable = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "opencode"), """
            #!/usr/bin/env python3
            import base64
            import http.server
            import json
            import os
            import pathlib
            import sys
            import time
            from urllib.parse import parse_qs, urlsplit

            args = sys.argv[1:]
            if args == ["acp"]:
                for line in sys.stdin:
                    req = json.loads(line)
                    method = req["method"]
                    if method == "initialize":
                        result = {"protocolVersion": 1}
                    elif method == "session/new":
                        result = {"sessionId": "acp-only", "models":{"currentModelId":"fixture/model"}}
                    elif method == "session/prompt":
                        with open("acp-prompts", "a") as log: log.write(line)
                        result = {"stopReason": "end_turn"}
                    else:
                        raise RuntimeError("unexpected ACP method")
                    print(json.dumps({"jsonrpc": "2.0", "id": req["id"], "result": result}), flush=True)
                    if method == "session/prompt": break
                sys.exit(0)
            assert len(args) == 3 and args[0] == "serve"
            host = args[1].split("=")[1]
            assert host == "127.0.0.1"
            port = int(args[2].split("=")[1])
            scope = os.getcwd()
            scenario = os.environ["OPENCODE_FIXTURE_SCENARIO"]
            secret = os.environ["OPENCODE_SERVER_PASSWORD"]
            assert len(secret) >= 32 and secret != "inherited-fixture-password"
            expected = "Basic " + base64.b64encode(("opencode:" + secret).encode()).decode()
            with open("starts", "a") as log: log.write(f"{os.getpid()}|{host}|{os.environ['HTTP_PROXY']}\n")

            class Handler(http.server.BaseHTTPRequestHandler):
                protocol_version = "HTTP/1.1"
                def log_message(self, *args):
                    pass
                def write_reply(self, status, body):
                    encoded = json.dumps(body).encode()
                    self.send_response(status)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(encoded)))
                    self.end_headers()
                    self.wfile.write(encoded)
                def accepted(self):
                    if scenario != "unsafe-auth" and self.headers.get("Authorization") != expected:
                        self.write_reply(401, {})
                        return False
                    with open("requests", "a") as log: log.write(self.command + " " + urlsplit(self.path).path + "\n")
                    return True
                def do_GET(self):
                    if not self.accepted(): return
                    path = urlsplit(self.path).path
                    if path == "/global/health":
                        self.write_reply(200, {"healthy": True, "version": "2.0.0" if pathlib.Path("switch-api").exists() else "1.4.0"})
                    elif path == "/session/ses_native" and pathlib.Path("native-session").exists():
                        assert parse_qs(urlsplit(self.path).query)["directory"] == [scope]
                        self.write_reply(200, {"id":"ses_native","directory":scope})
                    elif path == "/event":
                        assert self.headers["Accept"] == "text/event-stream"
                        self.send_response(200)
                        self.send_header("Content-Type", "text/event-stream")
                        self.end_headers()
                        # Socket remains open until the client tears it down, like a real SSE feed.
                        self.rfile.read(1)
                    else:
                        self.write_reply(404, {})
                def do_POST(self):
                    if not self.accepted(): return
                    assert parse_qs(urlsplit(self.path).query)["directory"] == [scope]
                    path = urlsplit(self.path).path
                    body = self.rfile.read(int(self.headers["Content-Length"])).decode()
                    if path == "/session":
                        pathlib.Path("native-session").touch()
                        self.write_reply(200, {"id":"ses_native","directory": "incorrect" if scenario == "foreign" else scope})
                    elif path == "/session/ses_native/message":
                        with open("prompts", "a") as log: log.write(body + "\n")
                        self.write_reply(200, {"parts":[{"type":"text","text":"done"}]})
                    else:
                        self.write_reply(404, {})

            with http.server.ThreadingHTTPServer((host, port), Handler) as server:
                if scenario != "no-ready": print(f"opencode server listening on http://{host}:{port}", flush=True)
                server.serve_forever()
            """);
        return new(_root.FullName, "only the first prompt",
            new("fixture", ProviderDriverKind.OpenCode, "fixture/model", ""), RuntimeMode.Auto, InteractionMode.Default,
            new(executable, [], new Dictionary<string, string>
            {
                ["OPENCODE_FIXTURE_SCENARIO"] = scenario,
                ["HTTP_PROXY"] = "http://127.0.0.1:1",
                ["OPENCODE_SERVER_PASSWORD"] = "inherited-fixture-password",
                ["XDG_DATA_HOME"] = Path.Combine(_root.FullName, "state")
            }));
    }

    private static async Task AwaitExit(int pid)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(7));
        while (IsRunning(pid)) await Task.Delay(30, deadline.Token);
    }

    private static bool IsRunning(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
