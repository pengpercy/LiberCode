using System.Diagnostics;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexAppServerStartupTests
{
    [Fact]
    public void LocalOriginatorDefaultsOnlyWhenNotExplicitlySet()
    {
        var start = new ProcessStartInfo("codex");
        start.Environment.Remove(CodexAppServerStartup.OriginatorOverride);
        CodexAppServerStartup.ApplyLocalOriginator(start);
        Assert.Equal("libercode", start.Environment[CodexAppServerStartup.OriginatorOverride]);

        start.Environment[CodexAppServerStartup.OriginatorOverride] = "fixture-caller";
        CodexAppServerStartup.ApplyLocalOriginator(start);
        Assert.Equal("fixture-caller", start.Environment[CodexAppServerStartup.OriginatorOverride]);
    }

    [Fact]
    public void ProbeKeepsStartupConfigurationButNotTurnOrTransportFlags()
    {
        var launch = new ProviderLaunch("codex", [], new Dictionary<string, string>());
        var prepared = CodexAppServerStartup.ForStartupProbe(launch,
            ["--strict-config", "--listen", "ws://localhost:4321", "--sandbox", "workspace-write", "--profile", "测试 space",
             "-c", "model_provider=\"fixture\"", "-c", "approval_policy = \"never\"", "-c' sandbox_mode '=danger-full-access",
             "--config=custom.key=false", "-cmodel_temperature=1", "--disable=plugins", "--", "--profile", "ignored"]);

        Assert.Equal(["--strict-config", "--profile", "测试 space", "-c", "model_provider=\"fixture\"",
            "--config=custom.key=false", "-cmodel_temperature=1", "--disable=plugins"], prepared.Arguments);
        Assert.Empty(launch.Arguments);
        Assert.Same(launch.Environment, prepared.Environment);
    }

    [Fact]
    public async Task ProbeAndTurnUseSameIdentityAndRequestedConfiguration()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-codex-startup-");
        try
        {
            var home = Directory.CreateDirectory(Path.Combine(root.FullName, "provider 家"));
            var work = Directory.CreateDirectory(Path.Combine(root.FullName, "work 空间"));
            var binary = Path.Combine(root.FullName, "codex fixture");
            await File.WriteAllTextAsync(binary, """
                #!/bin/sh
                if [ "$1" = --version ]; then
                  printf '%s\n' "$@" > "$CODEX_HOME/version-argv"
                  printf '%s\n' 'codex-cli 0.155.0'
                  exit 0
                fi
                printf '%s\n' "$@" > "$CODEX_HOME/app-server-argv"
                printf '%s\n' "$CODEX_INTERNAL_ORIGINATOR_OVERRIDE" > "$CODEX_HOME/originator"
                pwd -P > "$CODEX_HOME/cwd"
                while IFS= read -r line; do
                  case "$line" in
                    *'"method":"initialize"'*)
                      printf '%s\n' "$line" > "$CODEX_HOME/initialize"
                      printf '%s\n' '{"id":1,"result":{}}' ;;
                    *'"method":"account/read"'*) printf '%s\n' '{"id":2,"result":{"account":{"type":"chatgpt"}}}' ;;
                    *'"method":"model/list"'*) printf '%s\n' '{"id":3,"result":{"data":[{"id":"startup-fixture","displayName":"Fixture"}]}}' ;;
                    *'"method":"thread/start"'*) printf '%s\n' '{"id":2,"result":{"thread":{"id":"thread-fixture"}}}' ;;
                    *'"method":"turn/start"'*)
                      printf '%s\n' '{"id":3,"result":{"turn":{"id":"turn-fixture"}}}'
                      printf '%s\n' '{"method":"turn/completed","params":{"threadId":"thread-fixture","turn":{"id":"turn-fixture","status":"completed"}}}'
                      exit 0 ;;
                  esac
                done
                """ + "\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var setup = new ProviderSetup(root.FullName);
            const string profile = "team 空间";
            var instance = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.Codex) with
            {
                Configuration = new(BinaryPath: binary, HomePath: home.FullName, LaunchArguments: $"""--profile "{profile}" -c 'model_provider="fixture"'""")
            };
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));

            var detected = await setup.DetectAsync(instance, "", deadline.Token);
            Assert.Equal(ProviderHealth.Ready, detected.Health);
            Assert.Contains(detected.Instance.Models, model => model.Id == "startup-fixture");
            Assert.Equal(["--version"], await Read("version-argv"));
            var probeArguments = await Read("app-server-argv");
            Assert.Equal(["--profile", profile, "-c", "model_provider=\"fixture\"", "app-server"], probeArguments);
            Assert.Equal([Environment.GetEnvironmentVariable(CodexAppServerStartup.OriginatorOverride) ?? "libercode"],
                await Read("originator"));
            var probeClient = await ReadInitialize();

            var launch = Assert.IsType<ProviderLaunch>(setup.CreateLaunch(instance, ""));
            launch = launch with
            {
                Environment = new Dictionary<string, string>(launch.Environment)
                {
                    [CodexAppServerStartup.OriginatorOverride] = "fixture-override"
                }
            };
            var request = new ProviderTurnRequest(work.FullName, "fixture",
                new(instance.InstanceId, ProviderDriverKind.Codex, "startup-fixture", ""),
                RuntimeMode.ApprovalRequired, InteractionMode.Default, launch);
            var events = new List<ProviderStreamEvent>();
            await foreach (var item in new CodexCliDriver().ExecuteTurnAsync(request, deadline.Token))
                events.Add(item);
            Assert.Equal(ProviderStreamEventKind.Completed, events.Last().Kind);
            Assert.Equal(probeArguments, await Read("app-server-argv"));
            Assert.Equal(["fixture-override"], await Read("originator"));
            // Darwin exposes /var under /private/var as the physical directory.
            var actual = Assert.Single(await Read("cwd"));
            Assert.EndsWith(work.FullName, actual);
            Assert.Equal(probeClient, await ReadInitialize());
            Assert.Equal("libercode", probeClient.Name);
            Assert.Equal("LiberCode", probeClient.Title);
            Assert.True(Version.TryParse(probeClient.Version, out _));
            Assert.True(probeClient.Experimental);

            Task<string[]> Read(string file) => File.ReadAllLinesAsync(Path.Combine(home.FullName, file), deadline.Token);
            async Task<(string? Name, string? Title, string? Version, bool Experimental)> ReadInitialize()
            {
                using var doc = JsonDocument.Parse(Assert.Single(await Read("initialize")));
                var parameters = doc.RootElement.GetProperty("params");
                var info = parameters.GetProperty("clientInfo");
                return (info.GetProperty("name").GetString(), info.GetProperty("title").GetString(),
                    info.GetProperty("version").GetString(), parameters.GetProperty("capabilities").GetProperty("experimentalApi").GetBoolean());
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
