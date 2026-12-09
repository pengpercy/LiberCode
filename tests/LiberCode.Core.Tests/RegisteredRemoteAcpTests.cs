using System.Diagnostics;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class RegisteredRemoteAcpTests
{
    private const string Host = "fixture@acp.example.invalid";

    [Fact]
    public async Task RegisteredAcpPreviewUsesSameVerifiedCheckoutForProbePickerAndTextTurnWithoutCopyingProviderSecrets()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/ssh")) return;
        using var fixture = new RemoteFixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        var provider = fixture.Provider;
        var detected = await fixture.Setup.DetectAsync(provider, "", ct, registeredAcpDevice: fixture.Device);
        Assert.Equal(ProviderHealth.ReadyWithUnknownLogin, detected.Health);
        Assert.False(detected.Instance.IsAuthenticated);
        var model = Assert.Single(detected.Instance.Models, item => item.Id == "native-model");
        Assert.False(model.SupportsImageInput);
        Assert.True(File.Exists(fixture.PathInCheckout("session.json")));
        Assert.False(File.Exists(fixture.PathInCheckout("prompt.json")));

        var options = await fixture.Setup.ReadAcpModelOptionsAsync(provider, model, fixture.Checkout, "", ct, fixture.Device);
        Assert.Equal("low", options?.DefaultEffort);
        Assert.False(File.Exists(fixture.PathInCheckout("prompt.json")));
        var launch = Assert.IsType<ProviderLaunch>(await fixture.Setup.PrepareTurnLaunchAsync(provider, "", ct,
            fixture.Device, fixture.Checkout));
        Assert.Equal(fixture.Checkout, launch.Remote!.Directory);
        Assert.Empty(launch.Environment);

        var localStart = new ProcessStartInfo(launch.Executable);
        localStart.Environment["OPENAI_API_KEY"] = "synthetic-local-key";
        localStart.Environment["ANTHROPIC_API_KEY"] = "synthetic-local-token";
        localStart.Environment["HTTPS_PROXY"] = "synthetic-local-proxy";
        localStart.Environment["SSH_AUTH_SOCK"] = "/synthetic-local-socket";
        launch.Apply(localStart);
        var ssh = ProviderSetup.WrapRemote(localStart, launch);
        Assert.Equal(new[] { "HOME", "PATH" }, ssh.Environment.Keys.OrderBy(key => key));
        var arguments = ssh.ArgumentList.ToArray();
        Assert.Contains("StrictHostKeyChecking=yes", arguments);
        Assert.Contains("ClearAllForwardings=yes", arguments);
        Assert.Contains("PermitLocalCommand=no", arguments);
        Assert.Contains("SendEnv=-*", arguments);
        Assert.DoesNotContain(arguments, item => item.Contains("synthetic-local", StringComparison.Ordinal));

        var events = await ExecuteAsync(fixture.Request(launch), ct);
        Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.StartupPhase && item.Text == "connecting");
        Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.TextDelta && item.Text.Contains("fixture reply", StringComparison.Ordinal));
        Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.Completed);
        Assert.DoesNotContain(events, item => item.Kind == ProviderStreamEventKind.Error);
        var session = File.ReadAllText(fixture.PathInCheckout("session.json"));
        using var wire = JsonDocument.Parse(session);
        var parameters = wire.RootElement.GetProperty("params");
        Assert.Equal(fixture.Checkout, parameters.GetProperty("cwd").GetString());
        Assert.Empty(parameters.GetProperty("mcpServers").EnumerateArray());
        using var prompt = JsonDocument.Parse(File.ReadAllText(fixture.PathInCheckout("prompt.json")));
        var content = Assert.Single(prompt.RootElement.GetProperty("params").GetProperty("prompt").EnumerateArray());
        Assert.Equal("text", content.GetProperty("type").GetString());
        Assert.Equal("Synthetic text", content.GetProperty("text").GetString());
    }

    [Fact]
    public async Task NoRegistrationMismatchedScopeOrLocalSecretDoesNotStartSsh()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/ssh")) return;
        using var fixture = new RemoteFixture();
        var config = fixture.Provider;
        var setup = fixture.Setup;
        var ct = CancellationToken.None;
        var wrong = new ProviderDevice("other.example.invalid", "Other device");
        Assert.Equal(ProviderHealth.Misconfigured,
            (await setup.DetectAsync(config, "", ct, registeredAcpDevice: wrong)).Health);
        Assert.Equal(ProviderHealth.Misconfigured, (await setup.DetectAsync(config, "", ct)).Health);
        await Assert.ThrowsAsync<InvalidOperationException>(() => setup.PrepareTurnLaunchAsync(config, "", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => setup.PrepareTurnLaunchAsync(config, "", ct, fixture.Device, "/different"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => setup.PrepareTurnLaunchAsync(config, "synthetic-local-secret", ct, fixture.Device, fixture.Checkout));
        var unverified = Assert.IsType<ProviderLaunch>(setup.CreateLaunch(config, ""));
        Assert.Contains(await ExecuteAsync(fixture.Request(unverified), ct), item => item.Kind == ProviderStreamEventKind.Error);
        Assert.False(File.Exists(fixture.SshMarker));
    }

    [Fact]
    public async Task ScopeDriftAndLocalFilesCannotReachRemoteAgent()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/ssh")) return;
        using var fixture = new RemoteFixture();
        var ct = CancellationToken.None;
        var launch = Assert.IsType<ProviderLaunch>(await fixture.Setup.PrepareTurnLaunchAsync(fixture.Provider, "", ct,
            fixture.Device, fixture.Checkout));
        var request = fixture.Request(launch);
        File.Delete(fixture.SshMarker);
        Assert.Contains(await ExecuteAsync(request with { WorkingDirectory = fixture.Root }, ct),
            item => item.Kind == ProviderStreamEventKind.Error);
        Assert.Contains(await ExecuteAsync(request with { RuntimeMode = RuntimeMode.ApprovalRequired }, ct),
            item => item.Kind == ProviderStreamEventKind.Error);
        Assert.Contains(await ExecuteAsync(request with { Attachments = [new("not-opened.png", "image/png", "/synthetic-private")] }, ct),
            item => item.Kind == ProviderStreamEventKind.Error);
        Assert.False(File.Exists(fixture.SshMarker));

        var renamed = Path.Combine(fixture.Root, "other");
        Directory.Move(fixture.Checkout, renamed);
        Directory.CreateSymbolicLink(fixture.Checkout, renamed);
        Assert.Contains(await ExecuteAsync(request, ct), item => item.Kind == ProviderStreamEventKind.Error);
        Assert.True(File.Exists(fixture.SshMarker)); // the transport ran, but refused the stale physical cwd
        Assert.False(File.Exists(Path.Combine(renamed, "session.json")));
        Assert.False(File.Exists(Path.Combine(renamed, "prompt.json")));
    }

    [Fact]
    public async Task V1AgentOnPreviewRouteDoesNotReceiveFallbackPrompt()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/ssh")) return;
        using var fixture = new RemoteFixture();
        var ct = CancellationToken.None;
        File.WriteAllText(fixture.PathInCheckout("v1"), "");
        var result = await fixture.Setup.DetectAsync(fixture.Provider, "", ct, registeredAcpDevice: fixture.Device);
        Assert.Equal(ProviderHealth.AcpProtocolIncompatible, result.Health);
        var launch = Assert.IsType<ProviderLaunch>(await fixture.Setup.PrepareTurnLaunchAsync(fixture.Provider, "", ct,
            fixture.Device, fixture.Checkout));
        Assert.Contains(await ExecuteAsync(fixture.Request(launch), ct), item => item.Kind == ProviderStreamEventKind.Error);
        Assert.False(File.Exists(fixture.PathInCheckout("session.json")));
        Assert.False(File.Exists(fixture.PathInCheckout("prompt.json")));
        Assert.False(File.Exists(fixture.PathInCheckout("fallback.json")));
    }

    private static async Task<List<ProviderStreamEvent>> ExecuteAsync(ProviderTurnRequest request, CancellationToken caller)
    {
        using var token = CancellationTokenSource.CreateLinkedTokenSource(caller);
        token.CancelAfter(TimeSpan.FromSeconds(6));
        var messages = new List<ProviderStreamEvent>();
        var driver = new AcpClientDriver(ProviderDriverKind.AcpRegistry, "fixture", "unused", []);
        await foreach (var item in driver.ExecuteTurnAsync(request, token.Token))
            messages.Add(item);
        return messages;
    }

    private sealed class RemoteFixture : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("libercode-registered-acp-").FullName;
        internal string Checkout => Path.Combine(Root, "remote's checkout");
        internal string SshMarker => Path.Combine(Root, "transport.log");
        internal ProviderDevice Device { get; } = new(Host, "Fixture");
        internal ProviderSetup Setup { get; }
        internal ProviderInstanceInfo Provider { get; }
        internal string PathInCheckout(string name) => Path.Combine(Checkout, name);

        internal RemoteFixture()
        {
            Directory.CreateDirectory(Checkout);
            var binary = Path.Combine(Root, "agent's binary");
            var ssh = Path.Combine(Root, "fake-ssh");
            WriteExecutable(ssh, """
                #!/bin/sh
                while [ "$#" -gt 0 ] && [ "$1" != "--" ]; do shift; done
                test "$#" -eq 3 && test "$2" = 'fixture@acp.example.invalid' || exit 90
                printf '%s\n' fixture > '__TRANSPORT__'
                exec /bin/sh -c "$3"
                """.Replace("__TRANSPORT__", SshMarker, StringComparison.Ordinal));
            WriteExecutable(binary, """
                #!/bin/sh
                [ "$#" -eq 1 ] && [ "$1" = "configured 'argument'" ] || exit 91
                [ -z "${OPENAI_API_KEY+x}" ] && [ -z "${ANTHROPIC_API_KEY+x}" ] && [ -z "${HTTPS_PROXY+x}" ] || exit 92
                IFS= read -r init || exit 2
                if [ -f v1 ]; then
                    printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
                    IFS= read -r fallback && printf '%s\n' "$fallback" > fallback.json
                    exit 0
                fi
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":2,"info":{"name":"fixture","version":"1"},"capabilities":{"session":{"prompt":{"image":{}}}}}}'
                IFS= read -r session || exit 3
                printf '%s\n' "$session" > session.json
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session","configOptions":[{"category":"model","configId":"models","type":"select","currentValue":"native-model","options":[{"value":"native-model","name":"Native model"}]},{"category":"thinking","configId":"effort","type":"select","currentValue":"low","options":[{"value":"low","name":"Low"}]}]}}'
                IFS= read -r prompt || exit 0
                printf '%s\n' "$prompt" > prompt.json
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"messageId":"accepted"}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"user_message","messageId":"accepted","content":[]}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"state_update","state":"running"}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"agent_message_chunk","messageId":"answer","content":{"type":"text","text":"fixture reply"}}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"state_update","state":"idle","stopReason":"end_turn"}}}'
                """);
            Setup = new ProviderSetup(Root) { RemoteAcpFixtureSsh = ssh };
            Provider = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.AcpRegistry) with
            {
                Configuration = new(BinaryPath: binary, LaunchArguments: "\"configured 'argument'\"", RemoteHost: Host,
                    RemoteWorkingDirectory: Checkout, AcpV2Preview: true, Proxy: new(Https: "http://synthetic.local.invalid:1234"))
            };
        }

        internal ProviderTurnRequest Request(ProviderLaunch launch) =>
            new(Checkout, "Synthetic text", new(Provider.InstanceId, ProviderDriverKind.AcpRegistry, "native-model", ""),
                RuntimeMode.FullAccess, InteractionMode.Default, launch, Provider.Configuration);

        private static void WriteExecutable(string path, string script)
        {
            File.WriteAllText(path, script + "\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
