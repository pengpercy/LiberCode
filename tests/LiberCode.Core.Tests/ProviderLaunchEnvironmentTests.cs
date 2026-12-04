using System.Diagnostics;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderLaunchEnvironmentTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-agent-proxy-");
    private static readonly ProviderProxySettings Proxy = new(
        "http://127.0.0.1:8080", "http://127.0.0.1:8081", "", "localhost,127.0.0.1,.test");

    [Theory]
    [InlineData(ProviderDriverKind.Codex)]
    [InlineData(ProviderDriverKind.Claude)]
    [InlineData(ProviderDriverKind.Antigravity)]
    [InlineData(ProviderDriverKind.Cursor)]
    [InlineData(ProviderDriverKind.OpenCode)]
    [InlineData(ProviderDriverKind.Grok)]
    [InlineData(ProviderDriverKind.Kiro)]
    [InlineData(ProviderDriverKind.Fx)]
    [InlineData(ProviderDriverKind.Pi)]
    [InlineData(ProviderDriverKind.Muse)]
    [InlineData(ProviderDriverKind.AcpRegistry)]
    public async Task CliProbesAndTurnsUseTheSameInstanceProxy(ProviderDriverKind kind)
    {
        if (OperatingSystem.IsWindows()) return;
        var executable = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "fixture-cli"), "#!/bin/sh\n");
        var instance = Instance(kind, new(BinaryPath: executable, HomePath: "sample-profile", Proxy: Proxy));
        var setup = new ProviderSetup(_root.FullName);
        Assert.Null(ProviderSetup.Validate(kind, instance.Configuration!, ""));
        foreach (var launch in new[]
        {
            setup.CreateLaunch(instance, ""),
            setup.CreateLaunch(instance, "", forTurn: false),
            kind == ProviderDriverKind.AcpRegistry ? setup.CreateLaunch(instance, "", forTurn: false) : setup.CreateLogin(instance)
        })
        {
            var start = new ProcessStartInfo("fixture");
            start.Environment.Clear();
            start.Environment["HOME"] = "/home/fixture";
            start.Environment["https_proxy"] = "inherited-proxy";
            start.Environment["ALL_PROXY"] = "fallback-proxy";
            start.Environment["CLAUDECODE"] = "outer-session";
            start.Environment["CLAUDE_CODE_MESSAGING_TOKEN"] = "nested-fixture";
            Assert.IsType<ProviderLaunch>(launch).Apply(start);
            Assert.Equal(Proxy.Http, start.Environment["HTTP_PROXY"]);
            Assert.Equal(Proxy.Https, start.Environment["HTTPS_PROXY"]);
            Assert.Equal(Proxy.Https, start.Environment["https_proxy"]);
            Assert.Equal(Proxy.NoProxy, start.Environment["NO_PROXY"]);
            Assert.Equal("fallback-proxy", start.Environment["ALL_PROXY"]);
            Assert.Equal("/home/fixture", start.Environment["HOME"]);
            if (kind == ProviderDriverKind.Claude)
            {
                Assert.DoesNotContain("CLAUDECODE", start.Environment.Keys);
                Assert.DoesNotContain("CLAUDE_CODE_MESSAGING_TOKEN", start.Environment.Keys);
                Assert.Equal(Path.GetFullPath("sample-profile"), start.Environment["CLAUDE_CONFIG_DIR"]);
            }
            else Assert.Equal("outer-session", start.Environment["CLAUDECODE"]);
        }
    }

    [Fact]
    public void NoProxyInjectionForSshOrOpenCodeDirectHttp()
    {
        var launch = new ProviderLaunch("fixture", [], new Dictionary<string, string>());
        var remote = new ProviderConfiguration(RemoteHost: "fixture", Proxy: Proxy);
        var direct = new ProviderConfiguration(ServerUrl: "https://opencode.example", Proxy: Proxy);
        Assert.Same(launch, ProviderSetup.DecorateLocalLaunch(launch, ProviderDriverKind.Claude, remote));
        Assert.Same(launch, ProviderSetup.DecorateLocalLaunch(launch, ProviderDriverKind.OpenCode, direct));
        Assert.False(ProviderSetup.SupportsLocalProcessProxy(ProviderDriverKind.OpenCode, direct));
        Assert.Empty(launch.Environment);
    }

    [Theory]
    [InlineData("http://user:password@127.0.0.1:8888", "")]
    [InlineData("https://example.test/path", "")]
    [InlineData("http://example.test/?key=x", "")]
    [InlineData("file:///tmp/test", "")]
    [InlineData("http://example.test", "localhost\nTOKEN=x")]
    public void InvalidProxyCannotBePersistedThroughValidationOrForwarded(string https, string noProxy)
    {
        var config = new ProviderConfiguration(Proxy: new(Https: https, NoProxy: noProxy));
        Assert.NotNull(ProviderSetup.Validate(ProviderDriverKind.Cursor, config, ""));
        var launch = new ProviderLaunch("fixture", [], new Dictionary<string, string>());
        Assert.Same(launch, ProviderSetup.DecorateLocalLaunch(launch, ProviderDriverKind.Cursor, config));
    }

    [Fact]
    public void SocksProxyAndBypassPersistInProviderProfileWithoutChangingOtherInstances()
    {
        var proxy = Proxy with { All = "socks5h://127.0.0.1:1080" };
        var instance = Instance(ProviderDriverKind.Pi, new(Proxy: proxy));
        Assert.Null(ProviderSetup.Validate(ProviderDriverKind.Pi, instance.Configuration!, ""));
        var json = JsonSerializer.Serialize(instance, LiberCodeJsonContext.Default.ProviderInstanceInfo);
        var saved = JsonSerializer.Deserialize(json, LiberCodeJsonContext.Default.ProviderInstanceInfo);
        Assert.Equal(proxy, saved!.Configuration!.Proxy);
        var plain = new ProviderLaunch("fixture", [], new Dictionary<string, string>());
        var configured = Assert.IsType<ProviderLaunch>(ProviderSetup.DecorateLocalLaunch(plain, instance.Driver, saved.Configuration));
        Assert.Equal(proxy.All, configured.Environment["ALL_PROXY"]);
        Assert.Empty(plain.Environment);
    }

    [Fact]
    public async Task ScopedClaudeEnvironmentReachesTheActualChild()
    {
        if (OperatingSystem.IsWindows()) return;
        var command = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "claude-fixture"),
            """
            #!/bin/sh
            printf '%s|%s|%s|%s' "$HTTPS_PROXY" "$NO_PROXY" "$CLAUDECODE" "$HOME"
            """ + "\n");
        var setup = new ProviderSetup(_root.FullName);
        var launch = Assert.IsType<ProviderLaunch>(setup.CreateLaunch(Instance(ProviderDriverKind.Claude,
            new(BinaryPath: command, Proxy: Proxy)), ""));
        var start = new ProcessStartInfo(command)
        {
            UseShellExecute = false, RedirectStandardOutput = true, WorkingDirectory = _root.FullName
        };
        start.Environment["CLAUDECODE"] = "outer";
        start.Environment["HOME"] = _root.FullName;
        launch.Apply(start);
        using var child = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Equal($"{Proxy.Https}|{Proxy.NoProxy}||{_root.FullName}",
            await child.StandardOutput.ReadToEndAsync(timeout.Token));
        await child.WaitForExitAsync(timeout.Token);
        Assert.Equal(0, child.ExitCode);
    }

    private static ProviderInstanceInfo Instance(ProviderDriverKind driver, ProviderConfiguration config) =>
        new("fixture", driver, "Fixture", "", false, false, [], config);

    public void Dispose() => _root.Delete(recursive: true);
}
