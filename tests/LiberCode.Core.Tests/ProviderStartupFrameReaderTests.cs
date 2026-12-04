using System.Text;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderStartupFrameReaderTests
{
    [Fact]
    public async Task KeepsNotificationsBufferedBesideStartupReplyForTurnPump()
    {
        using var reader = new StringReader("startup\r\nnotify-a\nnotify-b\n");
        var startup = new ProviderStartupFrameReader(reader, 7);
        Assert.Equal("startup", await startup.ReadStartupLineAsync(default));
        await using var turn = new ProviderLineReader(startup.ReadUnboundedLineAsync, default);
        Assert.Equal("notify-a", await turn.ReadAsync(default));
        Assert.Equal("notify-b", await turn.ReadAsync(default));
        Assert.Null(await turn.ReadAsync(default));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    [InlineData("")]
    public async Task AllowsExactlyTheLimitAndHandlesEndOfStream(string separator)
    {
        using var reader = new StringReader("㐀🙂" + separator);
        var startup = new ProviderStartupFrameReader(reader, 3);
        Assert.Equal("㐀🙂", await startup.ReadStartupLineAsync(default));
        Assert.Null(await startup.ReadStartupLineAsync(default));
    }

    [Fact]
    public async Task HandlesCrLfSplitAtChunkBoundary()
    {
        var longLine = new string('x', 4095);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(longLine + "\r\nnext"));
        using var reader = new StreamReader(stream);
        var startup = new ProviderStartupFrameReader(reader, longLine.Length);
        Assert.Equal(longLine, await startup.ReadStartupLineAsync(default));
        Assert.Equal("next", await startup.ReadUnboundedLineAsync(default));
        Assert.Null(await startup.ReadUnboundedLineAsync(default));
    }

    [Fact]
    public async Task RejectsUnterminatedOversizeWithoutEchoingProviderContentOrResuming()
    {
        var marker = "private-startup-fixture";
        using var reader = new StringReader(new string('a', 4096) + marker);
        var startup = new ProviderStartupFrameReader(reader, 4100);
        var problem = await Assert.ThrowsAsync<ProviderStartupOutputLimitException>(() => startup.ReadStartupLineAsync(default).AsTask());
        Assert.DoesNotContain(marker, problem.Message);
        await Assert.ThrowsAsync<ProviderStartupOutputLimitException>(() => startup.ReadUnboundedLineAsync(default).AsTask());
    }

    [Fact]
    public async Task AlreadyCancelledReadDoesNotConsumeTheNextFrame()
    {
        using var reader = new StringReader("startup\n");
        var startup = new ProviderStartupFrameReader(reader);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => startup.ReadStartupLineAsync(stop.Token).AsTask());
        Assert.Equal("startup", await startup.ReadStartupLineAsync(default));
    }
}
