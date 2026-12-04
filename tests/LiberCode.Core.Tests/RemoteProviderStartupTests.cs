using System.Diagnostics;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class RemoteProviderStartupTests
{
    [Theory]
    [InlineData(ProviderDriverKind.Codex, "CODEX_HOME", "CLAUDE_CONFIG_DIR")]
    [InlineData(ProviderDriverKind.Claude, "CLAUDE_CONFIG_DIR", "CODEX_HOME")]
    public async Task ConfiguredRemoteProviderUsesRemoteHomeAndArgumentsWithoutSendingLocalProxy(
        ProviderDriverKind driver, string configKey, string otherConfigKey)
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/usr/bin/ssh")) return;
        var root = Directory.CreateTempSubdirectory("libercode-ssh-launch-");
        try
        {
            const string cwd = "work's tree";
            const string configHome = "config's home";
            const string host = "fixture@remote.example.invalid";
            const string prompt = "你好 ' \" $HOME";
            const string localProxy = "http://local-only.invalid:7890";
            Directory.CreateDirectory(Path.Combine(root.FullName, cwd));
            var executable = Path.Combine(root.FullName, "cli's bin");
            await File.WriteAllTextAsync(executable, """
                #!/bin/sh
                printf '%s\n' "${PWD##*/}" "$(printenv "$1")" "$2" "${FIXTURE_EMPTY-unset}" "${FIXTURE_LITERAL-unset}" "${HTTPS_PROXY-unset}"
                """);
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var setup = new ProviderSetup(root.FullName);
            var instance = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == driver) with
            {
                Configuration = new(BinaryPath: "~/cli's bin", HomePath: "~/" + configHome,
                    RemoteHost: host, RemoteWorkingDirectory: "~/" + cwd, Proxy: new(Https: localProxy))
            };
            var launch = Assert.IsType<ProviderLaunch>(setup.CreateLaunch(instance, "", forTurn: false));
            Assert.Equal(new KeyValuePair<string, string>(configKey, "~/" + configHome), Assert.Single(launch.Environment));
            launch = launch with { Environment = new Dictionary<string, string>(launch.Environment)
            {
                ["FIXTURE_EMPTY"] = "",
                ["FIXTURE_LITERAL"] = "~/not a path"
            } };

            var start = new ProcessStartInfo(launch.Executable) { UseShellExecute = false };
            start.Environment["HTTPS_PROXY"] = localProxy;
            start.Environment[otherConfigKey] = "/local-only";
            launch.Apply(start);
            start.ArgumentList.Add(configKey);
            start.ArgumentList.Add(prompt);
            var ssh = ProviderSetup.WrapRemote(start, launch);
            Assert.Equal(new[] { "-T", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes",
                "-o", "ConnectTimeout=8", "--", host }, ssh.ArgumentList.SkipLast(1));
            Assert.DoesNotContain(configKey, ssh.Environment.Keys);
            Assert.DoesNotContain(localProxy, ssh.ArgumentList[^1]);
            Assert.DoesNotContain(otherConfigKey, ssh.ArgumentList[^1]);

            // Execute the final command locally under an isolated fixture environment. Never invoke SSH.
            var shell = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
            shell.Environment.Clear();
            shell.Environment["HOME"] = root.FullName;
            shell.Environment["PATH"] = "/usr/bin:/bin";
            shell.ArgumentList.Add("-c");
            shell.ArgumentList.Add(ssh.ArgumentList[^1]);
            using var process = Process.Start(shell)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                Assert.Equal(0, process.ExitCode);
                Assert.Equal(new[] { cwd, Path.Combine(root.FullName, configHome),
                    prompt, "", "~/not a path", "unset", "" }, output.Split('\n'));
            }
            finally { ProviderProcess.Stop(process); }
        }
        finally { root.Delete(recursive: true); }
    }
}
