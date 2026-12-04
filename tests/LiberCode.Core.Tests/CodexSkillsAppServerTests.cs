using System.Diagnostics;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexSkillsAppServerTests
{
    [Fact]
    public async Task SameScopeReusesOneProcessAcrossSequentialAndConcurrentSkillsReads()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        var first = await fixture.ReadAsync();
        var simultaneous = await Task.WhenAll(fixture.ReadAsync(), fixture.ReadAsync());

        Assert.All(simultaneous, name => Assert.Equal(first, name));
        Assert.Single(fixture.Launched());
        Assert.Equal(3, File.ReadAllLines(Path.Combine(fixture.Root, "requests")).Length);
        var pid = int.Parse(Assert.Single(fixture.Launched()));

        fixture.Setup.CloseCodexSkillsAppServer();

        await WaitForExitAsync(pid);
    }

    [Fact]
    public async Task ProviderAccountWorkspaceAndConfigurationChangesNeverUsePreviousProcess()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        var first = await fixture.ReadAsync();
        var otherInstance = fixture.Instance with { InstanceId = "fixture-other" };
        var second = await fixture.ReadAsync(otherInstance);
        var path = Directory.CreateDirectory(Path.Combine(fixture.Root, "another workspace")).FullName;
        var third = await fixture.ReadAsync(otherInstance, path);
        var otherAccount = otherInstance with
        {
            Configuration = otherInstance.Configuration! with { CredentialProfileId = "fixture-account-b" }
        };
        var fourth = await fixture.ReadAsync(otherAccount, path);
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "config.toml"), "# synthetic change");
        var fifth = await fixture.ReadAsync(otherAccount, path);
        var sixth = await fixture.ReadAsync(otherAccount with
        {
            Configuration = otherAccount.Configuration! with { LaunchArguments = "--profile 'another profile'" }
        }, path);

        Assert.Equal(6, new[] { first, second, third, fourth, fifth, sixth }.Distinct().Count());
        Assert.Equal(6, fixture.Launched().Length);
        foreach (var exited in fixture.Launched().Take(5))
            await WaitForExitAsync(int.Parse(exited));
    }

    private static async Task WaitForExitAsync(int pid)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            using var process = Process.GetProcessById(pid);
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (ArgumentException) { } // Already reaped.
    }

    private sealed class Fixture(DirectoryInfo directory, ProviderInstanceInfo instance) : IDisposable
    {
        public string Root => directory.FullName;
        public ProviderInstanceInfo Instance => instance;
        public ProviderSetup Setup { get; } = new(directory.FullName) { EnableCodexSkillsAppServerReuse = true };
        public string[] Launched() => File.ReadAllLines(Path.Combine(Root, "launches"));

        public async Task<string> ReadAsync(ProviderInstanceInfo? provider = null, string? workspace = null)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var capable = await Setup.ReadComposerCapabilitiesAsync(provider ?? Instance, workspace ?? Root, "", deadline.Token);
            return Assert.Single(capable.Actions).Name;
        }

        public static async Task<Fixture> CreateAsync()
        {
            var root = Directory.CreateTempSubdirectory("libercode-codex-skills-");
            try
            {
                var binary = Path.Combine(root.FullName, "codex fixture");
                await File.WriteAllTextAsync(binary, """
                    #!/bin/sh
                    printf '%s\n' "$$" >> "$CODEX_HOME/launches"
                    while IFS= read -r line; do
                      id=${line#*\"id\":}; id=${id%%,*}
                      case "$line" in
                        *'"method":"initialize"'*)
                          printf '{"id":%s,"result":{}}\n' "$id" ;;
                        *'"method":"skills/list"'*'"forceReload":true'*)
                          printf '%s\n' "$id" >> "$CODEX_HOME/requests"
                          printf '{"id":%s,"result":{"data":[{"skills":[{"name":"fixture-%s","description":"Fixture only"}]}]}}\n' "$id" "$$" ;;
                        *'"method":"initialized"'*) ;;
                        *) exit 17 ;;
                      esac
                    done
                    """ + "\n");
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var instance = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.Codex) with
                {
                    Configuration = new(BinaryPath: binary, HomePath: root.FullName, CredentialProfileId: "fixture-account-a")
                };
                return new(root, instance);
            }
            catch
            {
                root.Delete(recursive: true);
                throw;
            }
        }

        public void Dispose()
        {
            Setup.CloseCodexSkillsAppServer();
            directory.Delete(recursive: true);
        }
    }
}
