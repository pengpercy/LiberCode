using System.Buffers.Binary;
using System.Text;
using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>Native analogues of T3 socketFrameParts.test.ts and Net.test.ts, not protocol equivalents.</summary>
public sealed class T3LocalFrameNativeTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(23)]
    [InlineData(4096)]
    public async Task NativeLengthFramingKeepsDistinctUnicodeMessagesAcrossFragmentedReads(int segmentSize)
    {
        var text = string.Concat(Enumerable.Repeat("é€😀x", 9 * 1024));
        var sent = new LoopbackSyncReply("snapshot", Rows: [new("escaped", text)]);
        using var bytes = new MemoryStream();
        await LoopbackSyncWire.WriteAsync(bytes, sent, LoopbackSyncJson.Default.LoopbackSyncReply,
            LoopbackSyncWire.MaxReplyBytes, CancellationToken.None);
        // The production serializer can escape code points. Add a second valid wire
        // message with raw UTF-8 so byte-level fragmentation of a code point is tested.
        var unescaped = Encoding.UTF8.GetBytes($$"""{"Status":"snapshot","Rows":[{"Key":"raw","Text":"{{text}}"}]}""");
        Assert.True(unescaped.Length > 48 * 1024);
        bytes.Write(Prefix(unescaped.Length));
        bytes.Write(unescaped);

        using var chunks = new FragmentedMemoryStream(bytes.ToArray(), segmentSize);
        var first = await ReadReply(chunks);
        var second = await ReadReply(chunks);
        Assert.Equal(new ReadOnlyProjectionRow("escaped", text), Assert.Single(first.Rows!));
        Assert.Equal(new ReadOnlyProjectionRow("raw", text), Assert.Single(second.Rows!));
        Assert.Equal(chunks.Length, chunks.Position);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(LoopbackSyncWire.MaxRequestBytes + 1)]
    public async Task InvalidNativeLengthsAreRejectedBeforeReadingOrAllocatingTheBody(int declaredLength)
    {
        using var stream = new FragmentedMemoryStream([.. Prefix(declaredLength), 1, 2, 3], 1);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            LoopbackSyncWire.ReadAsync(stream, LoopbackSyncJson.Default.LoopbackSyncRequest,
                LoopbackSyncWire.MaxRequestBytes, CancellationToken.None));
        Assert.Equal(4, stream.Position);
    }

    [Fact]
    public async Task TruncatedFrameFailsAndOversizeWriterDoesNotPublishAPrefix()
    {
        using var truncated = new FragmentedMemoryStream([.. Prefix(7), 1, 2], 2);
        await Assert.ThrowsAsync<EndOfStreamException>(() => ReadReply(truncated));
        using var notPublished = new MemoryStream();
        var oversized = new LoopbackSyncRequest(null, null, new string('x', LoopbackSyncWire.MaxRequestBytes),
            null, null, null);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            LoopbackSyncWire.WriteAsync(notPublished, oversized, LoopbackSyncJson.Default.LoopbackSyncRequest,
                LoopbackSyncWire.MaxRequestBytes, CancellationToken.None));
        Assert.Equal(0, notPublished.Length);
    }

    [Fact]
    public async Task ExistingLoopbackListenersGetDistinctEndpointsAndDoNotAuthorizeTheFixtureClient()
    {
        var scope = new GuestThreadScope("environment:fixture", "project:fixture", "thread:fixture");
        var feed = new LoopbackReadOnlySyncFeed(scope, []);
        await using var first = LoopbackReadOnlySyncServer.Start(feed, (_, _, _) => false, enabled: true);
        await using var second = LoopbackReadOnlySyncServer.Start(feed, (_, _, _) => false, enabled: true);
        Assert.True(first.Endpoint.Port is > 0 and <= 65_535);
        Assert.True(second.Endpoint.Port is > 0 and <= 65_535);
        Assert.NotEqual(first.Endpoint.Port, second.Endpoint.Port);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        foreach (var endpoint in new[] { first.Endpoint, second.Endpoint })
        {
            var client = new LoopbackReadOnlySyncClient(endpoint, "fixture", scope, new string('A', 64));
            Assert.Equal(LoopbackSyncStatus.Denied, await client.PullAsync(timeout.Token));
            Assert.Null(client.Projection);
        }
    }

    private static byte[] Prefix(int length)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, length);
        return buffer;
    }

    private static Task<LoopbackSyncReply> ReadReply(Stream stream) =>
        LoopbackSyncWire.ReadAsync(stream, LoopbackSyncJson.Default.LoopbackSyncReply,
            LoopbackSyncWire.MaxReplyBytes, CancellationToken.None);

    private sealed class FragmentedMemoryStream(byte[] input, int segmentSize) : MemoryStream(input, writable: false)
    {
        private int _reads;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            // Split the prefix even in fixtures with otherwise large transport reads.
            var ceiling = _reads++ % 7 == 0 ? 1 : segmentSize;
            return base.ReadAsync(buffer[..Math.Min(ceiling, buffer.Length)], cancellationToken);
        }
    }
}
