using LiberCode.Core.Processes;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LinuxZedDiscoveryTests
{
    [Fact]
    public async Task ReusesOneSuccessAt59SecondsAndReprobesAt60WithoutSliding()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var editor = new Fixture();
        var clock = new Clock();
        var calls = 0;
        var discovery = new LinuxZedDiscovery((file, _) =>
        {
            Assert.Equal(editor.FileName, file);
            calls++;
            return Task.FromResult(true);
        }, clock);
        Task<string?> Read() => discovery.FindAsync(null, editor.Bin, CancellationToken.None);

        Assert.Equal(editor.FileName, await Read());
        Assert.Equal(1, calls);
        clock.Seconds = 59;
        Assert.Equal(editor.FileName, await Read());
        Assert.Equal(1, calls);
        clock.Seconds = 60;
        Assert.Equal(editor.FileName, await Read());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RejectedMissingAndRedirectedCandidatesDoNotBecomeWarmEntries()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var editor = new Fixture();
        var calls = 0;
        var discovery = new LinuxZedDiscovery((_, _) => Task.FromResult(++calls > 1));
        Task<string?> Read() => discovery.FindAsync(null, editor.Bin, CancellationToken.None);

        Assert.Null(await Read());
        Assert.Equal(editor.FileName, await Read());
        Assert.Equal(2, calls);
        File.Move(editor.FileName, editor.FileName + ".old");
        Assert.Null(await Read());
        File.CreateSymbolicLink(editor.FileName, editor.FileName + ".old");
        Assert.Equal(editor.FileName, await Read());
        Assert.Equal(editor.FileName, await Read());
        Assert.Equal(4, calls);
    }

    [Fact]
    public async Task SearchScopeAndExecutableModeChangesInvalidateAConfirmedCandidate()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var editor = new Fixture();
        var calls = 0;
        var discovery = new LinuxZedDiscovery((file, _) =>
        {
            calls++;
            return Task.FromResult(OperatingSystem.IsLinux() && File.GetUnixFileMode(file).HasFlag(UnixFileMode.UserExecute));
        });
        var home = Path.Combine(editor.Bin, "user");
        var path = editor.Bin + ":" + Path.Combine(editor.Bin, "another");
        Assert.Equal(editor.FileName, await discovery.FindAsync(null, editor.Bin, CancellationToken.None));
        Assert.Equal(editor.FileName, await discovery.FindAsync(home, editor.Bin, CancellationToken.None));
        Assert.Equal(editor.FileName, await discovery.FindAsync(home, path, CancellationToken.None));
        Assert.Equal(3, calls);
        File.SetUnixFileMode(editor.FileName, UnixFileMode.UserRead);
        Assert.Null(await discovery.FindAsync(home, path, CancellationToken.None));
        Assert.Equal(4, calls);
    }

    [Fact]
    public async Task AnOlderScanCannotOverwriteTheNewerChoice()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var older = new Fixture();
        using var newer = new Fixture();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var discovery = new LinuxZedDiscovery((file, _) =>
        {
            calls++;
            return file == older.FileName ? gate.Task : Task.FromResult(true);
        });
        var pending = discovery.FindAsync(null, older.Bin, CancellationToken.None);
        try
        {
            Assert.False(pending.IsCompleted);
            Assert.Equal(newer.FileName, await discovery.FindAsync(null, newer.Bin, CancellationToken.None));
        }
        finally { gate.TrySetResult(true); }
        Assert.Null(await pending);
        Assert.Equal(newer.FileName, await discovery.FindAsync(null, newer.Bin, CancellationToken.None));
        Assert.Equal(2, calls);
    }

    private sealed class Clock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    private sealed class Fixture : IDisposable
    {
        public string Bin { get; } = Directory.CreateTempSubdirectory("lc-zed-entry-").FullName;
        public string FileName => Path.Combine(Bin, "zed");

        public Fixture()
        {
            if (!OperatingSystem.IsLinux()) return;
            File.WriteAllText(FileName, "#!/bin/sh\nexit 0\n");
            File.SetUnixFileMode(FileName, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        public void Dispose() => Directory.Delete(Bin, recursive: true);
    }
}
