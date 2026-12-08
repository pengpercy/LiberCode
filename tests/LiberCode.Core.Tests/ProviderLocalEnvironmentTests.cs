using System.Diagnostics;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderLocalEnvironmentTests
{
    [Fact]
    public async Task PiProbeTurnAndLoginUseOnlyTheirOwnProfileWithoutReplacingExplicitArgument()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-scoped-env-");
        try
        {
            var binary = await ExecutableFixture.WriteAsync(Path.Combine(directory.FullName, "pi"), """
                #!/bin/sh
                if [ "$1" = '--version' ]; then printf '0.80.1\n'; exit; fi
                profile=${PI_CODING_AGENT_DIR##*/}
                case "$1" in
                  --mode)
                    read -r first
                    case "$first" in
                      *'"type":"prompt"'*)
                        printf '{"type":"message_update","assistantMessageEvent":{"type":"text_delta","delta":"%s"}}\n' "$profile"
                        printf '{"type":"agent_end"}\n'
                        exit
                        ;;
                    esac
                    printf '{"id":"1","type":"response","command":"get_state","success":true,"data":{"model":{"provider":"fixture","id":"%s"}}}\n' "$profile"
                    read -r models
                    printf '{"id":"2","type":"response","command":"get_available_models","success":true,"data":{"models":[{"provider":"fixture","id":"%s","name":"%s"}]}}\n' "$profile" "$profile"
                    ;;
                  *) printf '%s\n' "$PI_CODING_AGENT_DIR" "$SSL_CERT_FILE" "$NODE_EXTRA_CA_CERTS" "$@" ;;
                esac
                """);
            var provider = BuiltInProviderCatalog.GetDefaultInstances().Single(i => i.Driver == ProviderDriverKind.Pi);
            var one = provider with { Configuration = new(BinaryPath: binary, LocalPaths: new(
                PiAgentDirectory: Path.Combine(directory.FullName, "one"),
                SslCertFile: Path.Combine(directory.FullName, "one.pem"),
                NodeExtraCaCerts: Path.Combine(directory.FullName, "node-one.pem"))) };
            var two = one with { InstanceId = one.InstanceId + "-two", Configuration = one.Configuration with {
                LocalPaths = one.Configuration.LocalPaths! with {
                    PiAgentDirectory = Path.Combine(directory.FullName, "two"), SslCertFile = "", NodeExtraCaCerts = ""
                }
            }};
            var setup = new ProviderSetup(directory.FullName);
            var statusOne = await setup.DetectAsync(one, "");
            var statusTwo = await setup.DetectAsync(two, "");
            Assert.Equal(ProviderHealth.Ready, statusOne.Health);
            Assert.Equal(ProviderHealth.Ready, statusTwo.Health);
            Assert.Contains(statusOne.Instance.Models, m => m.Id == "fixture/one");
            Assert.DoesNotContain(statusOne.Instance.Models, m => m.Id == "fixture/two");
            Assert.Contains(statusTwo.Instance.Models, m => m.Id == "fixture/two");

            foreach (var (instance, expected) in new[] { (one, "one"), (two, "two") })
            {
                var request = new ProviderTurnRequest(directory.FullName, "fixture prompt",
                    new(instance.InstanceId, ProviderDriverKind.Pi, "default", ""), RuntimeMode.FullAccess, InteractionMode.Default,
                    setup.CreateLaunch(instance, ""));
                var events = new List<ProviderStreamEvent>();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await foreach (var item in ProviderSetup.ExecutePiTurnAsync(request, timeout.Token)) events.Add(item);
                Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.TextDelta && item.Text == expected);
                Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.Completed);
                Assert.DoesNotContain(events, item => item.Kind == ProviderStreamEventKind.Error);
            }

            static async Task<string[]> ActualProcess(ProviderLaunch launch)
            {
                var start = new ProcessStartInfo(launch.Executable) { UseShellExecute = false, RedirectStandardOutput = true };
                start.Environment["SSL_CERT_FILE"] = "/inherited.pem";
                start.Environment.Remove("NODE_EXTRA_CA_CERTS");
                start.Environment["PI_CODING_AGENT_DIR"] = "/inherited";
                launch.Apply(start);
                using var process = Process.Start(start)!;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var stdout = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                Assert.Equal(0, process.ExitCode);
                return stdout.ReplaceLineEndings("\n").Split('\n');
            }

            Assert.Equal([Path.Combine(directory.FullName, "one"), Path.Combine(directory.FullName, "one.pem"),
                Path.Combine(directory.FullName, "node-one.pem"), ""], await ActualProcess(setup.CreateLaunch(one, "")!));
            Assert.Equal([Path.Combine(directory.FullName, "two"), "/inherited.pem", "", ""],
                await ActualProcess(setup.CreateLogin(two)!));
            var explicitDirectory = Path.Combine(directory.FullName, "explicit");
            var explicitArgs = one with { Configuration = one.Configuration with { LaunchArguments = $"--agent-dir \"{explicitDirectory}\"" } };
            Assert.Equal([Path.Combine(directory.FullName, "one"), Path.Combine(directory.FullName, "one.pem"),
                Path.Combine(directory.FullName, "node-one.pem"), "--agent-dir", explicitDirectory, ""],
                await ActualProcess(setup.CreateLogin(explicitArgs)!));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void LocalPathValidationRejectsRemoteBadPathsAndVariablesForWrongProvider()
    {
        var config = new ProviderConfiguration(LocalPaths: new(SslCertFile: "~/roots.pem"));
        Assert.Null(ProviderSetup.Validate(ProviderDriverKind.Pi, config, ""));
        Assert.NotNull(ProviderSetup.Validate(ProviderDriverKind.Pi, config with { RemoteHost = "some-host" }, ""));
        Assert.NotNull(ProviderSetup.Validate(ProviderDriverKind.OpenCode, config with { ServerUrl = "https://example.test" }, ""));
        Assert.NotNull(ProviderSetup.Validate(ProviderDriverKind.Pi, config with { LocalPaths = new(SslCertFile: "http://user:pass@example.test") }, ""));
        Assert.NotNull(ProviderSetup.Validate(ProviderDriverKind.Pi, config with { LocalPaths = new(SslCertFile: "relative.pem") }, ""));
        Assert.NotNull(ProviderSetup.Validate(ProviderDriverKind.Pi, config with { LocalPaths = new(SslCertFile: "~/a\nb") }, ""));
        Assert.NotNull(ProviderSetup.Validate(ProviderDriverKind.Codex, config with { LocalPaths = new(PiAgentDirectory: "~/.pi/agent") }, ""));
        var tempFile = Path.GetTempFileName();
        try
        {
            Assert.Contains("PI_CODING_AGENT_DIR", ProviderSetup.Validate(ProviderDriverKind.Pi,
                config with { LocalPaths = new(PiAgentDirectory: tempFile) }, ""));
        }
        finally { File.Delete(tempFile); }
    }

    [Fact]
    public void ProviderConfigurationRoundTripsKnownPathsAndKeepsOldRowsCompatible()
    {
        var schema = LiberCodeJsonContext.Default.ProviderConfiguration;
        var legacy = JsonSerializer.Deserialize("{}", schema)!;
        Assert.Null(legacy.LocalPaths);
        Assert.DoesNotContain("localPaths", JsonSerializer.Serialize(legacy, schema));
        var changed = legacy with { LocalPaths = new("~/.pi/profile", "~/roots.pem", "~/node.pem") };
        var saved = JsonSerializer.Serialize(changed, schema);
        Assert.Equal(changed, JsonSerializer.Deserialize(saved, schema));
    }

    [Fact]
    public async Task ScopedPathsDoNotOverrideManagedCodexOrClaudeCleanup()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-scoped-account-");
        try
        {
            var binary = await ExecutableFixture.WriteAsync(Path.Combine(directory.FullName, "fixture"), "#!/bin/sh\n");
            var setup = new ProviderSetup(directory.FullName);
            var paths = new ProviderLocalPaths(SslCertFile: "~/fixture.pem");
            var codex = BuiltInProviderCatalog.GetDefaultInstances().Single(i => i.Driver == ProviderDriverKind.Codex) with
            {
                Configuration = new(BinaryPath: binary, HomePath: "/must-not-win", LoginMethod: "managed",
                    CredentialProfileId: "test-profile", LocalPaths: paths, Proxy: new(Https: "http://127.0.0.1:8123"))
            };
            var launch = Assert.IsType<ProviderLaunch>(setup.CreateLaunch(codex, ""));
            Assert.Equal("", launch.Environment["OPENAI_API_KEY"]);
            Assert.NotEqual("/must-not-win", launch.Environment["CODEX_HOME"]);
            Assert.Equal("http://127.0.0.1:8123", launch.Environment["https_proxy"]);
            var profile = Path.Combine(directory.FullName, "claude");
            var claude = BuiltInProviderCatalog.GetDefaultInstances().Single(i => i.Driver == ProviderDriverKind.Claude) with
            {
                Configuration = new(BinaryPath: binary, HomePath: profile, LocalPaths: paths)
            };
            launch = Assert.IsType<ProviderLaunch>(setup.CreateLaunch(claude, ""));
            var start = new ProcessStartInfo(binary);
            start.Environment["CLAUDECODE"] = "1";
            launch.Apply(start);
            Assert.False(start.Environment.ContainsKey("CLAUDECODE"));
            Assert.Equal(profile, start.Environment["CLAUDE_CONFIG_DIR"]);
            Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "fixture.pem"), start.Environment["SSL_CERT_FILE"]);
        }
        finally { directory.Delete(recursive: true); }
    }
}
