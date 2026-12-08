using System.Buffers.Binary;
using LiberCode.Contracts;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ImageCompressionMetadataTests
{
    [Fact]
    public void ExactPixelBoundaryReadsOnlySyntheticHeaderAndDoesNotChangeBytes()
    {
        byte[] header = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82,
            0, 0, 0, 0, 0, 0, 0, 0, 8, 6, 0, 0, 0];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16), 2000);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(20), 1200);
        var original = header.ToArray();

        var dimensions = RasterHeaderDimensions.Read(header);

        Assert.Equal(new RasterDimensions(2000, 1200), dimensions);
        Assert.True(RasterHeaderDimensions.FitsPixelBudget(dimensions, 2_400_000));
        Assert.False(RasterHeaderDimensions.FitsPixelBudget(dimensions, 2_399_999));
        Assert.Equal(original, header);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void InvalidPixelBudgetsFailBeforeUnsignedComparison(int limit)
    {
        Assert.False(RasterHeaderDimensions.FitsPixelBudget(new RasterDimensions(1, 1), limit));
        Assert.False(RasterHeaderDimensions.FitsPixelBudget(null, limit));
    }

    [Fact]
    public void MissingMetadataIsAdvisoryAndDoesNotAuthorizeHeicOrImpossibleDimensions()
    {
        var heic = "0000ftypheic0000"u8;
        Assert.Null(RasterHeaderDimensions.Read(heic));
        Assert.False(AttachmentImagePolicy.IsProviderRaster("image/heic"));
        Assert.True(RasterHeaderDimensions.FitsPixelBudget(null, 16_000_000)); // still needs existing codec verification
        Assert.False(RasterHeaderDimensions.FitsPixelBudget(new RasterDimensions(0, 1200), 16_000_000));
        Assert.False(RasterHeaderDimensions.FitsPixelBudget(new RasterDimensions(uint.MaxValue, uint.MaxValue), 16_000_000));
    }
}
