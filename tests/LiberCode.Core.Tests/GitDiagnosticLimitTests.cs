using System.Text;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitDiagnosticLimitTests
{
    [Fact]
    public async Task SplitUtf8RetainsOnlyTheBytePrefixAndReportsTheFirstOverflow()
    {
        using var stream = new SmallReads("é雪\rdone"u8.ToArray());
        var prefix = await ProjectMachine.CollectGitErrorAsync(stream, 3, default);
        Assert.Equal("é\uFFFD", prefix.Text);
        Assert.True(prefix.Truncated);
        Assert.Equal(stream.Length, stream.Position);
        var failure = Assert.Throws<InvalidDataException>(() => { _ = prefix.RequireComplete(); });
        Assert.Equal(4L, Assert.IsType<long>(failure.Data["OutputLength"]));
        Assert.Contains("exceeded 3 bytes", failure.Message);
        Assert.DoesNotContain("done", failure.Message);
    }

    [Fact]
    public async Task TheLimitCountsTheBomAndTheEntireFirstOverrunningChunk()
    {
        var bytes = Encoding.UTF8.GetBytes("\uFEFFé\0\r");
        using var stream = new MemoryStream(bytes);
        var complete = await ProjectMachine.CollectGitErrorAsync(stream, bytes.Length, default);
        Assert.False(complete.Truncated);
        Assert.Equal("é\0\r", complete.RequireComplete());
        stream.Position = 0;
        var empty = await ProjectMachine.CollectGitErrorAsync(stream, 0, default);
        Assert.True(empty.Truncated);
        Assert.Equal("", empty.Text);
        Assert.Equal((long)bytes.Length, empty.FirstOverflow);
    }

    [Fact]
    public async Task CancellationWhileDrainingWinsOverAnEarlierOverflow()
    {
        using var source = new CancellationTokenSource();
        using var stream = new SmallReads("abc"u8.ToArray(), source);
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ProjectMachine.CollectGitErrorAsync(stream, 1, source.Token));
        Assert.Equal(source.Token, failure.CancellationToken);
        Assert.Equal(2L, stream.Position);
    }

    private sealed class SmallReads(byte[] bytes, CancellationTokenSource? stop = null) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == 2) stop?.Cancel();
            return base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
        }
    }

    [Fact]
    public async Task OnlyCappedGitDiagnosticsFailAndStdoutStillTakesPrecedence()
    {
        if (!OperatingSystem.IsLinux()) return;
        var temp = Directory.CreateTempSubdirectory("lc-git-diagnostic-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            const string script = "#!/bin/sh\nprintf '\\377\\000A'\nprintf 'é雪\\rdone' >&2\nexit 7\n";
            var git = await ExecutableFixture.WriteAsync(Path.Combine(temp.FullName, "git"), script);
            var other = await ExecutableFixture.WriteAsync(Path.Combine(temp.FullName, "other"), script);
            var expected = (7, "\u00ff\0A", "é雪\rdone");
            Assert.Equal(expected, await Run(git, null));
            Assert.Equal(expected, await Run(git, 10));
            Assert.Equal(expected, await Run(other, 3));
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => Run(git, 3));
            Assert.InRange(Assert.IsType<long>(error.Data["OutputLength"]), 4L, 10L);
            Assert.Contains("exceeded 3 bytes", error.Message);
            var both = await Assert.ThrowsAsync<InvalidDataException>(() => Run(git, 2));
            Assert.Equal("Git output exceeds the bounded preview size.", both.Message);

            Task<(int, string, string)> Run(string program, int? limit) => ExecutableFixture.RunAsync(() =>
                ProjectMachine.Local.RunLosslessLocalOutputAsync(temp.FullName, program, ["status"],
                    timeout.Token, maximumOutputBytes: limit));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
