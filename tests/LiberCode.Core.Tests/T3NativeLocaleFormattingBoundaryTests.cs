using System.Globalization;
using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeLocaleFormattingBoundaryTests
{
    [Fact]
    public void InjectedRegionalCultureControlsDatesWithoutSelectingACatalogOrChangingHostSettings()
    {
        const string earlier = "2026-03-14T15:07:00Z";
        var today = new DateTimeOffset(2026, 3, 16, 16, 0, 0, TimeSpan.Zero);
        var chosen = CultureInfo.GetCultureInfo("pt-BR-u-nu-latn");
        var formatter = new MessageTimestampFormatter(() => today, () => TimeZoneInfo.Utc, () => chosen, () => true);

        string brazilian = formatter.Format(earlier);
        chosen = CultureInfo.GetCultureInfo("pt-BR");
        Assert.Equal(formatter.Format(earlier), brazilian);
        Assert.Equal("14/3 15:07", brazilian);

        // This is supplied directly by the fixture, not a Portuguese-to-English
        // preference resolver. The native formatter must observe the supplied regional rules.
        chosen = CultureInfo.GetCultureInfo("en-US");
        Assert.Equal("3/14 15:07", formatter.Format(earlier));
    }
}
