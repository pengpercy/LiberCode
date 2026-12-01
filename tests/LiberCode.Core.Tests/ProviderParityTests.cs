using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderParityTests
{
    [Fact]
    public void RegistryUsesExactVersionsAndTheTargetPlatform()
    {
        using var source = JsonDocument.Parse("""
            {"agents":[
                {"id":"test","name":"Test","version":"1.2.3","distribution":{
                    "binary":{"darwin-aarch64":{"archive":"https://example.com/agent.zip","cmd":"bin/agent"}},
                    "npx":{"package":"@fixture/agent@1.2.3","args":["--acp"],"env":{"FIXTURE":"on"}},
                    "uvx":{"package":"fixture>=1.2"}
                }},
                {"id":"../escape","name":"Invalid","version":"1.2.3","distribution":{"npx":{"package":"agent@1.2.3"}}}
            ]}
            """);
        var mac = Assert.Single(ProviderSetup.ParseRegistry(source.RootElement, "darwin-aarch64"));
        Assert.Equal(new[] { "binary", "npx" }, mac.Distributions.Select(item => item.Kind));
        var linux = Assert.Single(ProviderSetup.ParseRegistry(source.RootElement, "linux-x86_64"));
        var distribution = Assert.Single(linux.Distributions);
        Assert.Equal("@fixture/agent@1.2.3", distribution.Package);
        Assert.Equal("--acp", Assert.Single(distribution.Arguments));
        Assert.Equal("on", distribution.Environment["FIXTURE"]);
    }

    [Fact]
    public async Task RegistryZipCannotWriteOutsideInstallDirectory()
    {
        var root = Directory.CreateTempSubdirectory("libercode-acp-test-");
        try
        {
            using var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var entry = new StreamWriter(archive.CreateEntry("../escaped").Open());
                entry.Write("fixture");
            }
            stream.Position = 0;
            var install = Directory.CreateDirectory(Path.Combine(root.FullName, "install"));
            await Assert.ThrowsAsync<InvalidDataException>(() => ProviderSetup.ExtractRegistryZipAsync(stream, install.FullName, CancellationToken.None));
            Assert.False(File.Exists(Path.Combine(root.FullName, "escaped")));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task SshProviderQuotesTheRemoteWorkingDirectoryAndPrompt()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/usr/bin/ssh")) return;
        Assert.False(ProviderSetup.IsValidSshHost("-oProxyCommand=tool"));
        Assert.True(ProviderSetup.IsValidSshHost("developer@fixture.example"));
        var root = Directory.CreateTempSubdirectory("libercode-ssh-test-");
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root.FullName, "project's folder"));
            var launch = new ProviderLaunch("printf", [], new Dictionary<string, string>(), new("fixture", folder.FullName));
            var start = new ProcessStartInfo("printf") { UseShellExecute = false };
            const string prompt = "literal 'quote' $(echo never-run) 中文";
            start.ArgumentList.Add("%s");
            start.ArgumentList.Add(prompt);
            var ssh = ProviderSetup.WrapRemote(start, launch);
            Assert.Contains("StrictHostKeyChecking=yes", ssh.ArgumentList);
            Assert.Contains("BatchMode=yes", ssh.ArgumentList);
            // Run only the constructed remote command locally. The SSH host is never contacted.
            var shell = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, UseShellExecute = false };
            shell.ArgumentList.Add("-c");
            shell.ArgumentList.Add(ssh.ArgumentList[^1]);
            using var proc = Process.Start(shell)!;
            Assert.Equal(prompt, await proc.StandardOutput.ReadToEndAsync());
            await proc.WaitForExitAsync();
            Assert.Equal(0, proc.ExitCode);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task ManagedCodexMatchesTheLoginIdAndUsesAScopedHome()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-codex-test-");
        try
        {
            var executable = Path.Combine(root.FullName, "codex-fixture");
            await File.WriteAllTextAsync(executable, """
                #!/bin/sh
                [ "$1" = app-server ] && [ -d "$CODEX_HOME" ] || exit 4
                while IFS= read -r line; do
                  case "$line" in
                    *'"method":"initialize"'*) printf '%s\n' '{"id":1,"result":{}}' ;;
                    *'"method":"account/login/start"'*)
                      printf '%s\n' '{"id":2,"result":{"type":"chatgpt","loginId":"fixture","authUrl":"https://auth.openai.com/test"}}'
                      printf '%s\n' '{"method":"account/login/completed","params":{"loginId":"unrelated","success":false}}'
                      printf '%s\n' '{"method":"account/login/completed","params":{"loginId":"fixture","success":true}}' ;;
                    *'"method":"account/read"'*) printf '%s\n' '{"id":3,"result":{"account":{"type":"chatgpt"}}}' ;;
                  esac
                done
                """);
            File.SetUnixFileMode(executable, UnixFileMode.UserExecute | UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var setup = new ProviderSetup(root.FullName);
            var instance = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.Codex) with
            {
                Configuration = new(BinaryPath: executable, LoginMethod: "managed", CredentialProfileId: "account-a")
            };
            var launch = Assert.IsType<ProviderLaunch>(setup.CreateLaunch(instance, ""));
            var second = Assert.IsType<ProviderLaunch>(setup.CreateLaunch(instance with
            {
                Configuration = instance.Configuration with { CredentialProfileId = "account-b" }
            }, ""));
            Assert.NotEqual(launch.Environment["CODEX_HOME"], second.Environment["CODEX_HOME"]);
            Assert.StartsWith(root.FullName, launch.Environment["CODEX_HOME"]);
            Uri? consent = null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            Assert.True(await setup.LoginCodexAccountAsync(instance, url => consent = url, timeout.Token));
            Assert.Equal("auth.openai.com", consent?.Host);
        }
        finally { root.Delete(recursive: true); }
    }
}
