using System.Diagnostics;
using System.Text.Json;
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

    [Fact]
    public async Task FailedWarmReadIsNotReplayedAndNextLookupReconnects()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        var first = await fixture.ReadAsync();
        await fixture.MarkAsync("disconnect-next");

        Assert.Empty((await fixture.TryReadAsync()).Actions);
        Assert.Single(fixture.Launched());
        Assert.Equal(2, fixture.Requests().Length);

        Assert.NotEqual(first, await fixture.ReadAsync());
        Assert.Equal(2, fixture.Launched().Length);
        Assert.Equal(3, fixture.Requests().Length);
    }

    [Fact]
    public async Task QueuedCancellationDoesNotRetireTheActiveLease()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        var first = await fixture.ReadAsync();
        using var activeDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await fixture.MarkAsync("hold");
        var active = fixture.TryReadAsync(activeDeadline.Token);
        await fixture.WaitForRequestCountAsync(2, activeDeadline.Token);
        using var caller = new CancellationTokenSource();
        var queued = fixture.ReadRawAsync(caller.Token);
        caller.Cancel();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await queued; });
            Assert.False(active.IsCompleted);
            Assert.Equal(2, fixture.Requests().Length);
        }
        finally { fixture.Unmark("hold"); }

        Assert.Equal(first, Assert.Single((await active).Actions).Name);
        Assert.Equal(first, await fixture.ReadAsync());
        Assert.Single(fixture.Launched());
    }

    [Fact]
    public async Task ActiveCancellationRetiresTheConnectionAndNeverResendsTheRequest()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        var first = await fixture.ReadAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        await fixture.MarkAsync("hold");
        var active = fixture.TryReadAsync(caller.Token);
        await fixture.WaitForRequestCountAsync(2, deadline.Token);
        caller.Cancel();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await active; });
            Assert.Single(fixture.Launched());
            Assert.Equal(2, fixture.Requests().Length);
            await WaitForExitAsync(int.Parse(Assert.Single(fixture.Launched())));
        }
        finally { fixture.Unmark("hold"); }

        Assert.NotEqual(first, await fixture.ReadAsync());
        Assert.Equal(2, fixture.Launched().Length);
    }

    [Fact]
    public async Task InvalidatingAccountRetiresActiveAndQueuedOldGeneration()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync();
        var first = await fixture.ReadAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await fixture.MarkAsync("hold");
        var active = fixture.ReadRawAsync(deadline.Token);
        await fixture.WaitForRequestCountAsync(2, deadline.Token);
        // ReadRawAsync reaches the in-use lease immediately; unlike the composer
        // method, there is no preceding asynchronous filesystem discovery.
        var queued = fixture.ReadRawAsync(deadline.Token);
        fixture.Setup.InvalidateCodexSkillsAppServer();
        fixture.Unmark("hold");

        Assert.Equal(JsonValueKind.Undefined, (await active).ValueKind);
        Assert.Equal(JsonValueKind.Undefined, (await queued).ValueKind);
        Assert.Single(fixture.Launched());
        Assert.Equal(2, fixture.Requests().Length);
        Assert.NotEqual(first, await fixture.ReadAsync());
        Assert.Equal(2, fixture.Launched().Length);
    }

    [Fact]
    public async Task IdleConnectionIsReapedBeforeNextRequestCreatesNewProcess()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync(TimeSpan.FromMilliseconds(250));
        var first = await fixture.ReadAsync();
        await WaitForExitAsync(int.Parse(Assert.Single(fixture.Launched())));

        Assert.NotEqual(first, await fixture.ReadAsync());
        Assert.Equal(2, fixture.Launched().Length);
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

    private sealed class Fixture(DirectoryInfo directory, ProviderInstanceInfo instance, TimeSpan idleTimeout) : IDisposable
    {
        public string Root => directory.FullName;
        public ProviderInstanceInfo Instance => instance;
        public ProviderSetup Setup { get; } = new(directory.FullName)
        {
            EnableCodexSkillsAppServerReuse = true,
            CodexSkillsIdleTimeout = idleTimeout
        };
        public string[] Launched() => File.ReadAllLines(Path.Combine(Root, "launches"));
        public string[] Requests() => File.ReadAllLines(Path.Combine(Root, "requests"));
        public Task MarkAsync(string name) => File.WriteAllTextAsync(Path.Combine(Root, name), "fixture");
        public void Unmark(string name) => File.Delete(Path.Combine(Root, name));

        public async Task WaitForRequestCountAsync(int minimum, CancellationToken ct)
        {
            while (Requests().Length < minimum)
                await Task.Delay(20, ct);
        }

        public Task<JsonElement> ReadRawAsync(CancellationToken ct) =>
            Setup.ReadCodexSkillsAsync(Instance, Setup.CreateLaunch(Instance, "")!, Root, ct);

        public Task<ProviderComposerCapabilities> TryReadAsync(CancellationToken ct = default) =>
            Setup.ReadComposerCapabilitiesAsync(Instance, Root, "", ct);

        public async Task<string> ReadAsync(ProviderInstanceInfo? provider = null, string? workspace = null)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var capable = await Setup.ReadComposerCapabilitiesAsync(provider ?? Instance, workspace ?? Root, "", deadline.Token);
            return Assert.Single(capable.Actions).Name;
        }

        public static async Task<Fixture> CreateAsync(TimeSpan? idleTimeout = null)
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
                          if [ -f "$CODEX_HOME/disconnect-next" ]; then
                            rm "$CODEX_HOME/disconnect-next"
                            exit 19
                          fi
                          while [ -f "$CODEX_HOME/hold" ]; do sleep 0.03; done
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
                return new(root, instance, idleTimeout ?? TimeSpan.FromSeconds(30));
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
