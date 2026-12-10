using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3RasterMetadataSeparationTests
{
    private const string RotatedPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAAAAACcgYFdAAAAGmVYSWZJSSoACAAAAAEAEgEDAAEAAAAGAAAAAAAAALdIESkAAAALSURBVHicY2CAAgAACQAB+1K4qQAAAABJRU5ErkJggg==";
    private const string OnePixelGif = "R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";

    [Theory]
    [InlineData(RotatedPng, "image/png", 3u, 2u, 6)]
    [InlineData(OnePixelGif, "image/gif", 1u, 1u, 1)]
    public void ValidLocalSnapshotsKeepOriginalMetadataAcrossAdvisoryProbes(
        string fixture, string mediaType, uint width, uint height, int orientation)
    {
        var bytes = Convert.FromBase64String(fixture);
        var original = bytes.ToArray();
        var dimensions = RasterHeaderDimensions.Read(bytes);
        Assert.Equal(new RasterDimensions(width, height), dimensions);
        Assert.Equal((ushort)orientation, RasterHeaderDimensions.ReadExifOrientation(bytes));
        Assert.Equal(new LocalMediaPreviewResult(mediaType, LocalMediaPreviewError.None),
            LocalMediaPreviewPolicy.Inspect(bytes, mediaType));
        var wrongType = mediaType == "image/png" ? "image/gif" : "image/png";
        Assert.Equal(new LocalMediaPreviewResult(null, LocalMediaPreviewError.TypeMismatch),
            LocalMediaPreviewPolicy.Inspect(bytes, wrongType));
        Assert.Equal(original, bytes);
    }

    [Fact]
    public void AdvisoryBudgetRejectsInvalidScalarParametersWithoutImageDecoding()
    {
        var dimensions = new RasterDimensions(3, 2);
        Assert.True(RasterHeaderDimensions.FitsPixelBudget(dimensions, 6));
        Assert.False(RasterHeaderDimensions.FitsPixelBudget(dimensions, 5));
        Assert.False(RasterHeaderDimensions.FitsPixelBudget(dimensions, 0));
        Assert.False(RasterHeaderDimensions.FitsPixelBudget(new RasterDimensions(0, 2), 6));
        Assert.False(RasterHeaderDimensions.FitsPixelBudget(new RasterDimensions(uint.MaxValue, uint.MaxValue), int.MaxValue));
        Assert.False(RasterHeaderDimensions.FitsPixelBudget(null, -1));
    }
}
