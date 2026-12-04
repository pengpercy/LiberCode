using LiberCode.Contracts;
using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ReadOnlyProjectionSnapshotLimitTests
{
    private const string Stream = "fixture:limits";
    private static readonly ReadOnlySyncVersionResult Version = ReadOnlySyncVersionNegotiation.Negotiate([2], [2]);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OversizedFieldAfterAValidRowLeavesLastVerifiedCheckpointUntouched(bool oversizedKey)
    {
        var current = Current();
        var row = oversizedKey
            ? new ReadOnlyProjectionRow(new string('k', ReadOnlyProjection.MaximumIdentifierCharacters + 1), "")
            : new ReadOnlyProjectionRow("new", new string('界', ReadOnlyProjection.MaximumRowTextCharacters + 1));
        var replacement = current.ReplaceSnapshot(Stream, 20, [new("saved", "unsafe prefix"), row], Version.Version);

        Assert.Equal(ProjectionSnapshotDisposition.LimitExceeded, replacement.Disposition);
        CheckOriginal(current, replacement.Projection);
        Assert.ThrowsAny<ArgumentException>(() => ReadOnlyProjection.RestoreCheckpoint(Stream,
            current.CaptureCheckpoint() with { Rows = [new("saved", "unsafe prefix"), row] }, Version));
    }

    [Fact]
    public void BoundedSnapshotStopsLazyEnumerationAfterTheFirstExcessRow()
    {
        var current = Current();
        var visited = 0;
        IEnumerable<ReadOnlyProjectionRow> TooMany()
        {
            for (var i = 0; i <= ReadOnlyProjection.MaximumRows; i++)
            {
                visited++;
                yield return new(FormattableString.Invariant($"row-{i}"), "");
            }
            throw new InvalidOperationException("Must not enumerate beyond the first excess row.");
        }

        var replacement = current.ReplaceSnapshot(Stream, 20, TooMany(), Version.Version);
        Assert.Equal(ReadOnlyProjection.MaximumRows + 1, visited);
        Assert.Equal(ProjectionSnapshotDisposition.LimitExceeded, replacement.Disposition);
        CheckOriginal(current, replacement.Projection);
    }

    [Fact]
    public void ExactAggregateLimitIsAcceptedButReplayGrowthDoesNotPublishAPrefix()
    {
        string[] keys = [.. Enumerable.Range(0, 32).Select(i => FormattableString.Invariant($"r{i:D2}"))];
        var countText = ReadOnlyProjection.MaximumSnapshotCharacters - keys.Sum(key => key.Length);
        var maxText = new string('x', ReadOnlyProjection.MaximumRowTextCharacters);
        var rows = keys.Select((key, index) => new ReadOnlyProjectionRow(key,
            index < keys.Length - 1 ? maxText : new string('界', countText - (keys.Length - 1) * maxText.Length))).ToArray();
        var current = Current();
        var exact = current.ReplaceSnapshot(Stream, 20, rows, Version.Version);
        var accepted = exact.Projection;
        Assert.Equal(ProjectionSnapshotDisposition.Replaced, exact.Disposition);
        Assert.Equal(20, accepted.Sequence);
        Assert.Equal(Version.Version, accepted.ProtocolVersion);
        Assert.Equal(ReadOnlyProjection.MaximumSnapshotCharacters, accepted.Rows.Sum(row => row.Key.Length + row.Value.Length));

        var over = current.ReplaceSnapshot(Stream, 21, [.. rows, new("extra", "")], Version.Version);
        Assert.Equal(ProjectionSnapshotDisposition.LimitExceeded, over.Disposition);
        CheckOriginal(current, over.Projection);

        var full = ReadOnlyProjection.RestoreCheckpoint(Stream, accepted.CaptureCheckpoint(), Version);
        var batch = full.ReplayBatch([
            new(Stream, 21, keys[0], maxText, Version.Version),
            new(Stream, 22, "extra", "", Version.Version)
        ]);
        Assert.Equal(ProjectionReplayDisposition.LimitExceeded, batch.Disposition);
        Assert.Null(batch.Projection);
        Assert.Equal(20, full.Sequence);
        Assert.False(full.Rows.ContainsKey("extra"));

        // Removing a row releases both its key and text budget.
        var freed = full.Apply(new(Stream, 21, keys[0], null, Version.Version));
        Assert.Equal(ProjectionIncrementDisposition.Applied, freed.Disposition);
        Assert.Equal(ProjectionIncrementDisposition.Applied,
            freed.Projection.Apply(new(Stream, 22, "extra", "", Version.Version)).Disposition);
    }

    [Fact]
    public void ForeignOrOlderSnapshotCannotReplaceCurrentState()
    {
        var current = Current();
        foreach (var (stream, sequence, version) in new[]
        {
            (Stream, 10, Version.Version),
            ("fixture:other-epoch", 20, Version.Version),
            (Stream, 20, (int?)1),
            (Stream, 20, (int?)null)
        })
        {
            var rejected = current.ReplaceSnapshot(stream, sequence, [new("saved", "unverified")], version);
            Assert.Equal(ProjectionSnapshotDisposition.InvalidSnapshot, rejected.Disposition);
            CheckOriginal(current, rejected.Projection);
        }
    }

    private static ReadOnlyProjection Current() =>
        ReadOnlyProjection.FromSnapshot(Stream, 10, [new("saved", "initial")], Version)
            .Apply(new(Stream, 11, "saved", "verified", Version.Version)).Projection;

    private static void CheckOriginal(ReadOnlyProjection expected, ReadOnlyProjection actual)
    {
        Assert.Same(expected, actual);
        Assert.Equal(11, actual.Sequence);
        Assert.Equal("verified", Assert.Single(actual.Rows).Value);
        Assert.Equal(new ReadOnlyProjectionIncrement(Stream, 11, "saved", "verified", Version.Version),
            actual.CaptureCheckpoint().LatestReplay);
    }
}
