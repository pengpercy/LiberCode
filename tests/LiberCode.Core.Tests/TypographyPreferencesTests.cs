using LiberCode.Core.Appearance;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TypographyPreferencesTests
{
    [Theory]
    [InlineData(16, 12, 10.5, false)]
    [InlineData(20, 15, 13, true)]
    public void UnsetOverridesFollowBaseWithoutChangingWordBreak(
        double basis, double code, double terminal, bool wordBreak)
    {
        Assert.Equal(new ResolvedTypography(basis, code, terminal, wordBreak, false, false),
            new TypographyPreferences(basis, CodeWordBreak: wordBreak).Resolve());
    }

    [Fact]
    public void ResettingOneOverrideDoesNotChangeTheOther()
    {
        var preferences = new TypographyPreferences(20, 11, 11.25, true);
        Assert.Equal(new ResolvedTypography(20, 11, 11.5, true, true, true), preferences.Resolve());
        Assert.Equal(new ResolvedTypography(20, 15, 11.5, true, false, true),
            (preferences with { CodeFontSize = null }).Resolve());
    }
}
