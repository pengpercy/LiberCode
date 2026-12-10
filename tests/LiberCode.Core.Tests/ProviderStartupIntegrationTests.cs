using System.Net;
using System.Net.Sockets;
using System.Text;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderStartupIntegrationTests
{
    [Theory]
    [InlineData(ProviderDriverKind.Kiro, true, 18001, 18002)]
    [InlineData(ProviderDriverKind.Fx, false, 18002, 18001)]
    public async Task ProbeThenRouteAndStartFreshAfterInterruptedInvocation(
        ProviderDriverKind kind, bool cancel, int localProxyPort, int siblingProxyPort)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-startup-e2e-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var work = root.CreateSubdirectory("this workspace").FullName;
            var binary = await WriteProviderAsync(root, kind, localProxyPort);
            var siblingKind = kind == ProviderDriverKind.Kiro ? ProviderDriverKind.Fx : ProviderDriverKind.Kiro;
            var siblingBinary = await WriteProviderAsync(root, siblingKind, siblingProxyPort);
            var setup = new ProviderSetup(root.FullName);
            var router = new ProviderRouter();
            var instance = Configure(kind, binary, localProxyPort);
            var sibling = Configure(siblingKind, siblingBinary, siblingProxyPort);

            // Probe two real adapters through a shared setup, before routing either turn.
            var detected = await setup.DetectAsync(instance, "", timeout.Token);
            var second = await setup.DetectAsync(sibling, "", timeout.Token);
            Assert.Equal(ProviderHealth.Ready, detected.Health);
            Assert.Equal(ProviderHealth.Ready, second.Health);
            Assert.All(detected.Instance.Models, model => Assert.Equal(kind, model.Driver));
            Assert.All(second.Instance.Models, model => Assert.Equal(siblingKind, model.Driver));
            var launch = Assert.IsType<ProviderLaunch>(await setup.PrepareTurnLaunchAsync(detected.Instance, "", timeout.Token));
            var adapter = Assert.IsAssignableFrom<IStreamingProviderDriver>(router.Resolve(detected.Instance.Driver));
            var model = Assert.Single(detected.Instance.Models, model => model.Id == "default");
            var request = new ProviderTurnRequest(work, "initial-input",
                new(detected.Instance.InstanceId, kind, model.Id, ""),
                RuntimeMode.ApprovalRequired, InteractionMode.Default, launch, detected.Instance.Configuration);
            var trace = Path.Combine(work, "wire");

            var blocked = await RunAsync(adapter, request with { InteractionMode = InteractionMode.Plan }, timeout.Token);
            Assert.Equal(ProviderStreamEventKind.Error, Assert.Single(blocked).Kind);
            Assert.False(File.Exists(trace));

            var first = await RunAsync(adapter, request, timeout.Token);
            Assert.Contains(first, item => item.Kind == ProviderStreamEventKind.Completed);
            Assert.Contains(first, item => item.Kind == ProviderStreamEventKind.ApprovalRequired);

            if (cancel)
            {
                using var caller = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                var interrupted = RunAsync(adapter, request with { Prompt = "cancelled-input" }, caller.Token);
                while (!File.Exists(Path.Combine(work, "cancel-ready")) && !interrupted.IsCompleted)
                    await Task.Delay(20, timeout.Token);
                Assert.False(interrupted.IsCompleted);
                caller.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await interrupted; });
            }
            else
            {
                await File.WriteAllTextAsync(Path.Combine(work, "reject-startup"), "", timeout.Token);
                var failed = await RunAsync(adapter, request with { Prompt = "must-not-be-sent" }, timeout.Token);
                Assert.Equal(ProviderStreamEventKind.Error, Assert.Single(failed).Kind);
                File.Delete(Path.Combine(work, "reject-startup"));
            }

            var next = await RunAsync(adapter, request with { Prompt = "fresh-input" }, timeout.Token);
            Assert.Contains(next, item => item.Kind == ProviderStreamEventKind.Completed);
            Assert.Contains(next, item => item.Kind == ProviderStreamEventKind.ApprovalRequired);
            var lines = await File.ReadAllLinesAsync(trace, timeout.Token);
            Assert.Equal(3, lines.Count(line => line == $"launched:{kind}:{localProxyPort}"));
            Assert.DoesNotContain(lines, line => line.Contains($"launched:{siblingKind}:", StringComparison.Ordinal));
            Assert.Single(lines, line => line.Contains("initial-input", StringComparison.Ordinal));
            Assert.Single(lines, line => line.Contains("fresh-input", StringComparison.Ordinal));
            Assert.DoesNotContain(lines, line => line.Contains("must-not-be-sent", StringComparison.Ordinal));
            Assert.Equal(cancel ? 1 : 0, lines.Count(line => line.Contains("cancelled-input", StringComparison.Ordinal)));
            Assert.Equal(2, lines.Count(line => line.Contains("reject-fixture", StringComparison.Ordinal)));
            if (kind == ProviderDriverKind.Kiro)
            {
                var autopilot = lines.Where(line => line.Contains("\"configId\":\"autopilot\"", StringComparison.Ordinal)).ToArray();
                Assert.Equal(3, autopilot.Length);
                Assert.All(autopilot, line => Assert.Contains("\"value\":\"off\"", line));
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task OpenCodeLoopbackDoesNotSubmitRestrictedTurnAndCanStartTheNextAllowedTurn()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var setup = new ProviderSetup(Path.GetTempPath());
        var adapter = Assert.IsAssignableFrom<IStreamingProviderDriver>(new ProviderRouter().Resolve(ProviderDriverKind.OpenCode));
        var config = new ProviderConfiguration(ServerUrl: $"http://{listener.LocalEndpoint}/root", Proxy: new(NoProxy: "*"));
        var instance = new ProviderInstanceInfo("open-loopback", ProviderDriverKind.OpenCode,
            "Loopback", "", false, false, [], config);

        var detection = setup.DetectAsync(instance, "fixture-pass", token);
        // A configured v1 server does not expose v2 metadata.
        await RespondAsync("GET /root/api/info", "{}", "404 Not Found");
        await RespondAsync("GET /root/global/health", """{"healthy":true,"version":"1.2.3"}""");
        await RespondAsync("GET /root/provider", """{"connected":["fixture"],"all":[{"id":"fixture","name":"Fixture","models":{"model":{"id":"model","name":"Model"}}}]}""");
        var detected = await detection;
        Assert.Equal(ProviderHealth.Ready, detected.Health);
        var model = Assert.Single(detected.Instance.Models);
        var launch = Assert.IsType<ProviderLaunch>(await setup.PrepareTurnLaunchAsync(detected.Instance, "fixture-pass", token));
        var request = new ProviderTurnRequest(Path.GetTempPath(), "never-replayed",
            new(detected.Instance.InstanceId, ProviderDriverKind.OpenCode, model.Id, ""),
            RuntimeMode.ApprovalRequired, InteractionMode.Default, launch, config);
        var rejected = await RunAsync(adapter, request, token);
        Assert.Equal(ProviderStreamEventKind.Error, Assert.Single(rejected).Kind);
        Assert.False(listener.Pending());

        var accepted = RunAsync(adapter, request with { Prompt = "fresh-open-input", RuntimeMode = RuntimeMode.FullAccess }, token);
        await RespondAsync("POST /root/session?", """{"id":"fresh-session"}""");
        using var streamClient = await listener.AcceptTcpClientAsync(token);
        await ReadRequestAsync(streamClient, "GET /root/event?");
        await streamClient.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nTransfer-Encoding: chunked\r\n\r\n"), token);
        var body = await RespondAsync("POST /root/session/fresh-session/message?", """{"parts":[{"type":"text","text":"ok"}]}""");
        Assert.Contains("fresh-open-input", body);
        Assert.DoesNotContain("never-replayed", body);
        var events = await accepted;
        Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.Completed);
        Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.TextDelta && item.Text == "ok");

        async Task<string> RespondAsync(string route, string result, string status = "200 OK")
        {
            using var client = await listener.AcceptTcpClientAsync(token);
            var input = await ReadRequestAsync(client, route);
            var payload = Encoding.UTF8.GetBytes(result);
            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: {payload.Length}\r\n\r\n"), token);
            await client.GetStream().WriteAsync(payload, token);
            return input;
        }

        async Task<string> ReadRequestAsync(TcpClient client, string route)
        {
            using var reader = new StreamReader(client.GetStream(), leaveOpen: true);
            Assert.StartsWith(route, Assert.IsType<string>(await reader.ReadLineAsync(token)));
            var length = 0;
            var auth = false;
            while (await reader.ReadLineAsync(token) is { Length: > 0 } line)
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(line.AsSpan("Content-Length:".Length), System.Globalization.CultureInfo.InvariantCulture);
                if (line.Equals("Authorization: Basic b3BlbmNvZGU6Zml4dHVyZS1wYXNz", StringComparison.OrdinalIgnoreCase))
                    auth = true;
            }
            Assert.True(auth);
            if (length == 0) return ""; // The next bytes, if any, belong to another request.
            var content = new char[length];
            var read = await reader.ReadBlockAsync(content, token);
            Assert.Equal(length, read);
            return new string(content);
        }
    }

    private static ProviderInstanceInfo Configure(ProviderDriverKind kind, string binary, int proxyPort) =>
        new(kind.ToString(), kind, kind.ToString(), "", false, false, [],
            new(BinaryPath: binary, Proxy: new(Http: $"http://127.0.0.1:{proxyPort}")));

    private static async Task<List<ProviderStreamEvent>> RunAsync(IStreamingProviderDriver adapter, ProviderTurnRequest request,
        CancellationToken ct)
    {
        var events = new List<ProviderStreamEvent>();
        await foreach (var item in adapter.ExecuteTurnAsync(request, ct))
        {
            if (item.Kind == ProviderStreamEventKind.ApprovalRequired)
                item.Approval!.TryDecide(ProviderApprovalDecision.Deny);
            events.Add(item);
        }
        return events;
    }

    private static Task<string> WriteProviderAsync(DirectoryInfo root, ProviderDriverKind kind, int proxyPort) =>
        ExecutableFixture.WriteAsync(Path.Combine(root.FullName, kind.ToString()), $$$$"""
            #!/bin/sh
            [ "$HTTP_PROXY" = 'http://127.0.0.1:{{{{proxyPort}}}}' ] || exit 91
            case "$*" in
              --version) printf '%s\n' 1.2.3; exit ;;
              'whoami --format json') printf '%s\n' '{"accountType":"fixture"}'; exit ;;
              'chat --list-models --format json') printf '%s\n' '{"models":[]}'; exit ;;
              'status --json') printf '%s\n' '{"auth":"configured","model":"default"}'; exit ;;
              acp|'acp --agent-engine=v3 --auth-method=cli') ;;
              *) exit 92 ;;
            esac
            printf '%s\n' 'launched:{{{{kind}}}}:{{{{proxyPort}}}}' >> wire
            while IFS= read -r line; do
              printf '%s\n' "$line" >> wire
              case "$line" in
                *'"method":"initialize"'*)
                  if [ -f reject-startup ]; then
                    printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":999}}'
                  else
                    printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
                  fi ;;
                *'"method":"session/new"'*)
                  printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session","modes":{"currentModeId":"ask","availableModes":[{"id":"ask"}]}}}' ;;
                *'"method":"session/set_config_option"'*)
                  printf '%s\n' '{"jsonrpc":"2.0","id":5,"result":{}}' ;;
                *'"method":"session/prompt"'*)
                  case "$line" in
                    *cancelled-input*) : > cancel-ready ;;
                    *) printf '%s\n' '{"jsonrpc":"2.0","id":11,"method":"session/request_permission","params":{"sessionId":"fixture-session","toolCall":{"title":"Fixture"},"options":[{"kind":"allow_once","optionId":"allow-fixture"},{"kind":"reject_once","optionId":"reject-fixture"}]}}' ;;
                  esac ;;
                *'"id":11'*) printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}' ;;
              esac
            done
            """ + "\n");
}
