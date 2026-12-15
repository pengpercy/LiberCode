using System.Diagnostics;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeAutoCompactWindowTests
{
    private const string Key = "CLAUDE_CODE_AUTO_COMPACT_WINDOW";

    private static ProviderConfiguration Configuration(string value) =>
        JsonSerializer.Deserialize(JsonSerializer.Serialize(new { autoCompactWindow = value }),
            LiberCodeJsonContext.Default.ProviderConfiguration)!;

    [Theory]
    [InlineData("300k")]
    [InlineData("50000")]
    [InlineData("1000001")]
    [InlineData("0100000")]
    [InlineData("３０００００")]
    [InlineData("300000\n")]
    public void InvalidWindowsCannotBeSavedOrUsedForLaunch(string value)
    {
        var config = Configuration(value) with { BinaryPath = Environment.ProcessPath! };
        Assert.NotNull(ProviderSetup.Validate(ProviderDriverKind.Claude, config, ""));
        var setup = new ProviderSetup(Path.GetTempPath());
        var instance = new ProviderInstanceInfo("test", ProviderDriverKind.Claude, "Fixture", "", false, false, [], config);
        Assert.Null(setup.CreateLaunch(instance, ""));
    }

    [Fact]
    public async Task ExplicitWindowOnlyOverridesClaudeTurnsAndNeverAddsSettingsArguments()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-claude-window-");
        try
        {
            var setup = new ProviderSetup(directory.FullName);
            var executable = OperatingSystem.IsWindows() ? Environment.ProcessPath! :
                await ExecutableFixture.WriteAsync(Path.Combine(directory.FullName, "fixture"),
                    "#!/bin/sh\nprintf '%s:%s' \"$CLAUDE_CODE_AUTO_COMPACT_WINDOW\" \"$1\"\n");
            var schema = LiberCodeJsonContext.Default.ProviderConfiguration;
            var original = JsonSerializer.Deserialize("{}", schema)!;
            Assert.DoesNotContain("autoCompactWindow", JsonSerializer.Serialize(original, schema));
            var instance = new ProviderInstanceInfo("test", ProviderDriverKind.Claude, "Fixture", "", false, false, [],
                original with { BinaryPath = executable, LaunchArguments = "--x" });
            var inherited = new ProcessStartInfo(executable);
            inherited.Environment[Key] = "500000";
            setup.CreateLaunch(instance, "")!.Apply(inherited);
            Assert.Equal("500000", inherited.Environment[Key]);
            if (!OperatingSystem.IsWindows() && File.Exists("/usr/bin/ssh"))
            {
                var remote = instance with { Configuration = Configuration("300000") with
                {
                    BinaryPath = executable, LaunchArguments = "--x", RemoteHost = "fixture.invalid",
                    RemoteWorkingDirectory = directory.FullName
                } };
                var remoteLaunch = Assert.IsType<ProviderLaunch>(setup.CreateLaunch(remote, ""));
                var command = new ProcessStartInfo(executable);
                remoteLaunch.Apply(command);
                var ssh = ProviderSetup.WrapRemote(command, remoteLaunch);
                Assert.DoesNotContain(Key, ssh.Environment.Keys);
                // Inspect the prepared remote command without ever starting SSH.
                Assert.Contains(Key + "=", ssh.ArgumentList[^1]);
                Assert.Contains("300000", ssh.ArgumentList[^1]);
                Assert.DoesNotContain(Key, setup.CreateLaunch(remote, "", forTurn: false)!.Environment.Keys);
            }

            foreach (var tokens in new[] { "100000", "300000", "999999", "1000000" })
            {
                var config = Configuration(tokens) with { BinaryPath = executable, LaunchArguments = "--x" };
                var edited = instance with { Configuration = config };
                Assert.Null(ProviderSetup.Validate(ProviderDriverKind.Claude, config, ""));
                Assert.NotNull(ProviderSetup.Validate(ProviderDriverKind.Codex, config, ""));
                Assert.DoesNotContain(Key, setup.CreateLaunch(edited, "", forTurn: false)!.Environment.Keys);
                Assert.DoesNotContain(Key, setup.CreateLogin(edited)!.Environment.Keys);
                var launch = await setup.PrepareTurnLaunchAsync(edited, "", CancellationToken.None);
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true };
                start.Environment[Key] = "500000";
                Assert.IsType<ProviderLaunch>(launch).Apply(start);
                Assert.Equal(tokens, start.Environment[Key]);
                Assert.Equal(["--x"], start.ArgumentList);
                if (!OperatingSystem.IsWindows())
                {
                    using var process = Process.Start(start)!;
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                    await process.WaitForExitAsync(timeout.Token);
                    Assert.Equal(0, process.ExitCode);
                    Assert.Equal(tokens + ":--x", output);
                }
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
