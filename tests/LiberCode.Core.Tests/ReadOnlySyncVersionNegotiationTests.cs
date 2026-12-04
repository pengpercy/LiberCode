using LiberCode.Contracts;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ReadOnlySyncVersionNegotiationTests
{
    [Fact]
    public void SelectsHighestVersionBothSidesExplicitlyOfferRegardlessOfOrderOrDuplicates()
    {
        int[] client = [3, 7, int.MaxValue, 5, 7];
        int[] server = [6, 3, 7, 8, 3];

        var result = ReadOnlySyncVersionNegotiation.Negotiate(client, server);

        Assert.Equal(ReadOnlySyncVersionDisposition.Selected, result.Disposition);
        Assert.Equal(7, result.Version);
        Assert.Equal(result, ReadOnlySyncVersionNegotiation.Negotiate(server, client));
        Assert.Equal(7, client[1]);
        Assert.Equal(6, server[0]);
    }

    [Fact]
    public void DisjointSparseOrEmptyOffersNeverInferSupportOrReturnAFallback()
    {
        foreach (var result in new[]
        {
            ReadOnlySyncVersionNegotiation.Negotiate([1, 4], [2, 3]),
            ReadOnlySyncVersionNegotiation.Negotiate([int.MaxValue], [1]),
            ReadOnlySyncVersionNegotiation.Negotiate([], [1]),
            ReadOnlySyncVersionNegotiation.Negotiate([1], []),
            ReadOnlySyncVersionNegotiation.Negotiate([], [])
        })
        {
            Assert.Equal(ReadOnlySyncVersionDisposition.NoCommonVersion, result.Disposition);
            Assert.Null(result.Version);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void InvalidOfferIsRejectedEvenWhenItAlsoNamesACommonVersion(int malformed)
    {
        foreach (var result in new[]
        {
            ReadOnlySyncVersionNegotiation.Negotiate([1, malformed], [1]),
            ReadOnlySyncVersionNegotiation.Negotiate([1], [malformed, 1])
        })
        {
            Assert.Equal(ReadOnlySyncVersionDisposition.InvalidOffer, result.Disposition);
            Assert.Null(result.Version);
        }
    }

    [Fact]
    public void OfferLimitAppliesToBothSidesIncludingDuplicateEntries()
    {
        var atLimit = Enumerable.Repeat(int.MaxValue, ReadOnlySyncVersionNegotiation.MaxOfferEntries).ToArray();
        int[] aboveLimit = [.. atLimit, int.MaxValue];
        Assert.Equal(int.MaxValue, ReadOnlySyncVersionNegotiation.Negotiate(atLimit, atLimit).Version);

        foreach (var result in new[]
        {
            ReadOnlySyncVersionNegotiation.Negotiate(aboveLimit, atLimit),
            ReadOnlySyncVersionNegotiation.Negotiate(atLimit, aboveLimit)
        })
        {
            Assert.Equal(ReadOnlySyncVersionDisposition.InvalidOffer, result.Disposition);
            Assert.Null(result.Version);
        }
    }
}
