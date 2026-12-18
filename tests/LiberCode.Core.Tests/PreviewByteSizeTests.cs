using System.Globalization;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PreviewByteSizeTests
{
    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(1536L, "1.50 KB")]
    [InlineData(1048576L, "1.00 MB")]
    public void FrozenByteSizesMatchEnglishLabels(long bytes, string label) =>
        Assert.Equal(label, PreviewByteSize.Format(bytes, CultureInfo.GetCultureInfo("en-US")));

    [Theory]
    [InlineData(1023L, "1023 B")]
    [InlineData(10234L, "9.99 KB")]
    [InlineData(10235L, "10.0 KB")]
    [InlineData(102400L, "100 KB")]
    [InlineData(1048167L, "1.00 MB")]
    public void UsesRoundedSignificantDigitsAndPromotesOverflowingUnits(long bytes, string label) =>
        Assert.Equal(label, PreviewByteSize.Format(bytes, CultureInfo.GetCultureInfo("en-US")));

    [Fact]
    public void ScaledSeparatorFollowsPreviewLocale() =>
        Assert.Equal("1,50 KB", PreviewByteSize.Format(1536, CultureInfo.GetCultureInfo("de-DE")));
}
