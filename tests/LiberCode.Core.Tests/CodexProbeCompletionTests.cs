using System.Diagnostics;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexProbeCompletionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SuccessfulLocalLookupClosesStdinAndDrainsShutdownOutput(bool catalog)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync("normal");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        if (catalog)
        {
            var result = await fixture.Setup.DetectAsync(fixture.Instance, "", deadline.Token);
            Assert.Equal(ProviderHealth.Ready, result.Health);
            Assert.Contains(result.Instance.Models, model => model.Id == "fixture-codex");
        }
        else
        {
            var result = await fixture.Setup.ReadComposerCapabilitiesAsync(fixture.Instance, fixture.Root, "", deadline.Token);
            Assert.Contains(result.Actions, action => action.IsSkill && action.Name == "fixture-skill");
        }

        // The CLI observes EOF first, then emits enough text to fill a pipe and
        // marks a second milestone only when the parent has drained that text.
        Assert.True(fixture.Marked("stdin-eof"));
        Assert.True(fixture.Marked("graceful-exit"));
        await AssertStoppedAsync(fixture, deadline.Token);
    }

    [Fact]
    public async Task ProbeStillRunningAfterEofIsStoppedWithoutLosingSuccessfulCatalog()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync("hang-after-eof");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));

        var result = await fixture.Setup.DetectAsync(fixture.Instance, "", deadline.Token);

        Assert.Equal(ProviderHealth.Ready, result.Health);
        Assert.True(fixture.Marked("stdin-eof"));
        Assert.False(fixture.Marked("graceful-exit"));
        await AssertStoppedAsync(fixture, deadline.Token);
    }

    [Fact]
    public async Task IncompleteCatalogDoesNotWaitForGracefulProbeCompletion()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync("bad-catalog");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));

        var result = await fixture.Setup.DetectAsync(fixture.Instance, "", deadline.Token);

        Assert.Equal(ProviderHealth.ModelCatalogUnavailable, result.Health);
        Assert.False(fixture.Marked("stdin-eof"));
        await AssertStoppedAsync(fixture, deadline.Token);
    }

    [Fact]
    public async Task CallerCancellationWhileWaitingForCatalogRemainsCancellation()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = await Fixture.CreateAsync("pending-catalog");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var pending = fixture.Setup.DetectAsync(fixture.Instance, "", caller.Token);
        while (!fixture.Marked("catalog-request") && !pending.IsCompleted)
            await Task.Delay(20, limit.Token);
        Assert.True(fixture.Marked("catalog-request"));
        Assert.False(pending.IsCompleted);
        caller.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await pending; });
        Assert.False(fixture.Marked("stdin-eof"));
        await AssertStoppedAsync(fixture, limit.Token);
    }

    private static async Task AssertStoppedAsync(Fixture fixture, CancellationToken ct)
    {
        var text = await File.ReadAllTextAsync(Path.Combine(fixture.Root, "pid"), ct);
        Assert.True(int.TryParse(text, out var pid));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var process = Process.GetProcessById(pid);
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (ArgumentException) { } // Already reaped.
    }

    private sealed class Fixture(DirectoryInfo directory, ProviderSetup setup, ProviderInstanceInfo instance) : IDisposable
    {
        public string Root => directory.FullName;
        public ProviderSetup Setup => setup;
        public ProviderInstanceInfo Instance => instance;
        public bool Marked(string name) => File.Exists(Path.Combine(Root, name));

        public static async Task<Fixture> CreateAsync(string mode)
        {
            var root = Directory.CreateTempSubdirectory("libercode-codex-probe-");
            try
            {
                var binary = Path.Combine(root.FullName, "codex-fixture");
                await File.WriteAllTextAsync(Path.Combine(root.FullName, "mode"), mode);
                await File.WriteAllTextAsync(binary, """
                    #!/bin/sh
                    if [ "$1" = --version ]; then
                      printf '%s\n' 'codex-cli 0.155.0'
                      exit 0
                    fi
                    [ "$1" = app-server ] || exit 22
                    printf '%s\n' "$$" > "$CODEX_HOME/pid"
                    mode=$(cat "$CODEX_HOME/mode")
                    while IFS= read -r line; do
                      case "$line" in
                        *'"method":"initialize"'*) printf '%s\n' '{"id":1,"result":{}}' ;;
                        *'"method":"account/read"'*) printf '%s\n' '{"id":2,"result":{"account":{"type":"chatgpt"}}}' ;;
                        *'"method":"model/list"'*)
                          printf '%s\n' requested > "$CODEX_HOME/catalog-request"
                          case "$mode" in
                            bad-catalog) printf '%s\n' '{"id":3,"result":{}}' ;;
                            pending-catalog) ;;
                            *) printf '%s\n' '{"id":3,"result":{"data":[{"id":"fixture-codex","displayName":"Fixture"}]}}' ;;
                          esac ;;
                        *'"method":"skills/list"'*)
                          printf '%s\n' '{"id":2,"result":{"data":[{"skills":[{"name":"fixture-skill","description":"Fixture"}]}]}}' ;;
                      esac
                    done
                    printf '%s\n' eof > "$CODEX_HOME/stdin-eof"
                    if [ "$mode" = hang-after-eof ]; then
                      while :; do :; done
                    fi
                    /bin/dd if=/dev/zero bs=131072 count=1 2>/dev/null
                    printf '%s\n' done > "$CODEX_HOME/graceful-exit"
                    """ + "\n");
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var instance = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.Codex) with
                {
                    Configuration = new(BinaryPath: binary, HomePath: root.FullName)
                };
                return new(root, new ProviderSetup(root.FullName), instance);
            }
            catch
            {
                root.Delete(recursive: true);
                throw;
            }
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
