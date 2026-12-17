using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class NewProjectFolderSlugTests
{
    public static TheoryData<string, string> FrozenNames => new()
    {
        { "Pinball Stats", "pinball-stats" },
        { "  Café & Crème!  ", "cafe-creme" },
        { "Đặt tên dự án", "dat-ten-du-an" },
        { "Straßenbahn GROẞ", "strassenbahn-gross" },
        { "Łódź sklep", "lodz-sklep" },
        { "Øl på Þingvellir ı", "ol-pa-thingvellir-i" },
        { "Aŉa", "ana" },
        { "../../etc", "etc" },
        { "🎱🎱", "project" },
        { new string('a', 63) + " b", new string('a', 63) },
        { "Con", "con-project" },
        { "LPT1", "lpt1-project" },
        { "console", "console" },
    };

    [Theory]
    [MemberData(nameof(FrozenNames))]
    public void NamesANewProjectsFolderFromAnyTypedName(string title, string expected)
    {
        Assert.True(NewProjectFolderSlug.TryCreate(title, out var actual));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BoundedInputRejectsInvalidUnicodeOrOverLimitWithoutAName()
    {
        Assert.False(NewProjectFolderSlug.TryCreate("\uD800", out var invalid));
        Assert.Empty(invalid);
        Assert.False(NewProjectFolderSlug.TryCreate(new string('x', NewProjectFolderSlug.MaximumTitleLength + 1), out var oversized));
        Assert.Empty(oversized);
        Assert.True(NewProjectFolderSlug.TryCreate(new string('x', NewProjectFolderSlug.MaximumTitleLength), out var bounded));
        Assert.Equal(new string('x', 64), bounded);
    }
}
