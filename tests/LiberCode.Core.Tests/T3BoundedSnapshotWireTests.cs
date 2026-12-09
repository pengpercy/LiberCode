using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3BoundedSnapshotWireTests
{
    private static readonly GuestThreadScope Scope = new("fixture-env", "fixture-project", "fixture-thread");

    [Fact]
    public async Task ApprovedBoundedRowsRoundTripThroughIndependentProductionJsonFrames()
    {
        const string first = "café\r\nsecond line 😀\t\"quoted\"";
        const string nearLimit = "end😀" + "\n";
        var longText = new string('界', ReadOnlyProjection.MaximumRowTextCharacters - nearLimit.Length) + nearLimit;
        var feed = new LoopbackReadOnlySyncFeed(Scope, [new("exact", first), new("empty", ""), new("limit", longText)]);
        var original = feed.Read(null, null);
        var decoded = await WireCopy(original);
        Assert.NotSame(original.Rows, decoded.Rows);
        Assert.Equal(original.Epoch, decoded.Epoch);
        Assert.Equal(original.Sequence, decoded.Sequence);
        Assert.Equal(original.Rows, decoded.Rows);
        var restored = ReadOnlyProjection.FromSnapshot(decoded.Epoch!, decoded.Sequence!.Value, decoded.Rows!,
            LoopbackReadOnlySyncFeed.SelectVersion());
        Assert.Equal(first, restored.Rows["exact"]);
        Assert.Equal("", restored.Rows["empty"]);
        Assert.Equal(longText, restored.Rows["limit"]);
    }

    [Fact]
    public async Task ConflictingSnapshotsCannotReplaceAnExactExistingWatermarkOrLoseItsReceipt()
    {
        var protocol = LoopbackReadOnlySyncFeed.SelectVersion();
        var feed = new LoopbackReadOnlySyncFeed(Scope, [new("first", "old"), new("second", "")]);
        var wire = await WireCopy(feed.Read(null, null));
        var original = ReadOnlyProjection.FromSnapshot(wire.Epoch!, wire.Sequence!.Value, wire.Rows!, protocol);
        var receipt = new ReadOnlyProjectionIncrement(original.Stream, original.Sequence + 1, "first", "verified", protocol.Version);
        var current = original.Apply(receipt).Projection;

        var equal = await WireCopy(wire with { Sequence = current.Sequence, Rows = [new("second", ""), new("first", "verified")] });
        var accepted = current.ReplaceSnapshot(equal.Epoch!, equal.Sequence!.Value, equal.Rows!, equal.Version);
        Assert.Equal(ProjectionSnapshotDisposition.Replaced, accepted.Disposition);
        Assert.Same(current, accepted.Projection);
        Assert.Equal(receipt, accepted.Projection.CaptureCheckpoint().LatestReplay);
        Assert.Equal(ProjectionIncrementDisposition.Duplicate, accepted.Projection.Apply(receipt).Disposition);

        ReadOnlyProjectionRow[][] invalid =
        [
            [new("first", "verified")],                           // omitted row
            [new("first", "different"), new("second", "")],      // changed body
            [new("first", "verified"), new("first", "")],        // duplicate row and lost owner
        ];
        foreach (var rows in invalid)
        {
            var altered = await WireCopy(equal with { Rows = rows });
            var rejected = current.ReplaceSnapshot(altered.Epoch!, altered.Sequence!.Value, altered.Rows!, altered.Version);
            Assert.Equal(ProjectionSnapshotDisposition.InvalidSnapshot, rejected.Disposition);
            Assert.Same(current, rejected.Projection);
            Assert.Equal(receipt, rejected.Projection.CaptureCheckpoint().LatestReplay);
        }
    }

    [Fact]
    public void MalformedUnicodeIsRejectedBeforeSerializationCouldReplaceIt()
    {
        var malformed = new string((char)0xD800, 1);
        Assert.Throws<ArgumentException>(() => new LoopbackReadOnlySyncFeed(Scope, [new("bad", malformed)]));
        Assert.Throws<ArgumentException>(() => new LoopbackReadOnlySyncFeed(Scope, [new(malformed, "bad")]));

        var feed = new LoopbackReadOnlySyncFeed(Scope, [new("first", "verified")]);
        Assert.Equal(ProjectionIncrementDisposition.InvalidIncrement, feed.Publish(Scope, "first", malformed));
        Assert.Equal(0, feed.Read(null, null).Sequence);
        Assert.Equal("verified", Assert.Single(feed.Read(null, null).Rows!).Text);
    }

    [Theory]
    [InlineData("""{"Status":"snapshot","Sequence":"0"}""")]
    [InlineData("""{"Status":"snapshot","Sequence":0,"Sequence":1}""")]
    [InlineData("""{"Status":"snapshot","Rows":[{"Key":"a","Text":"typed","BodyOmitted":true}]}""")]
    public async Task NativeDeserializerRejectsNonExactLocalContractShapes(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var frame = new byte[sizeof(int) + bytes.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, bytes.Length);
        bytes.CopyTo(frame, sizeof(int));
        using var reader = new MemoryStream(frame, writable: false);
        await Assert.ThrowsAsync<JsonException>(() => LoopbackSyncWire.ReadAsync(reader, LoopbackSyncJson.Default.LoopbackSyncReply,
            LoopbackSyncWire.MaxReplyBytes, CancellationToken.None));
    }

    private static async Task<LoopbackSyncReply> WireCopy(LoopbackSyncReply original)
    {
        using var output = new MemoryStream();
        await LoopbackSyncWire.WriteAsync(output, original, LoopbackSyncJson.Default.LoopbackSyncReply,
            LoopbackSyncWire.MaxReplyBytes, CancellationToken.None);
        using var input = new MemoryStream(output.ToArray(), writable: false);
        return await LoopbackSyncWire.ReadAsync(input, LoopbackSyncJson.Default.LoopbackSyncReply,
            LoopbackSyncWire.MaxReplyBytes, CancellationToken.None);
    }
}
