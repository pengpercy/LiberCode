using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class StaticHtmlDocumentTests
{
    [Fact]
    public void FrozenStaticFragmentKeepsOnlyInertStructuredTextAndDecodesEntitiesOnce()
    {
        const string source = """
            <script>alert(1)</script><style>@import "https://fixture.invalid/style.css";</style><iframe src="https://fixture.invalid"></iframe>
            <img src="https://fixture.invalid/tracker.png" onerror="alert(1)"><img src="data:image/svg+xml;base64,PHN2Zz4=
            "><img src="data:image/png;base64,iVBORw0KGgo ="><img src="data:image/png;base64,iVBORw0KGgo="><img src="data:image/png;base64,iVBORw0K
            Ggo=
            "><table><tr><td>Research</td></tr></table><ol start="5" reversed="" type="i"><li value="4">Step</li></ol><a href="https://fixture.invalid">Results</a>
            """;
        var document = Assert.IsType<StaticHtmlDocument>(StaticHtmlDocument.Parse(source));
        Assert.Collection(document.Blocks,
            block => Assert.Equal("Research", Assert.Single(Assert.Single(Assert.IsType<StaticHtmlTable>(block).Rows))),
            block => Assert.Equal("iv. Step", Assert.Single(Assert.IsType<StaticHtmlOrderedList>(block).Items)),
            block => Assert.Equal("Results", Assert.IsType<StaticHtmlText>(block).Text));
        var escaped = Assert.IsType<StaticHtmlDocument>(StaticHtmlDocument.Parse("<table><tr><td>&amp;lt; &lt;img&gt; 😀</td></tr></table>"));
        Assert.Equal("&lt; <img> 😀", Assert.Single(Assert.Single(Assert.IsType<StaticHtmlTable>(Assert.Single(escaped.Blocks)).Rows)));
    }

    [Theory]
    [InlineData("<section><table><tr><td>Research</td></tr></table></section>")]
    [InlineData("<script>unterminated<table><tr><td>Research</td></tr></table>")]
    [InlineData("<script>nested <script></script><table><tr><td>Research</td></tr></table>")]
    [InlineData("<img src='a' src='b'><table><tr><td>Research</td></tr></table>")]
    [InlineData("<img src=x><table><tr><td>Research</td></tr></table>")]
    [InlineData("<img src='a' onclick='x'><table><tr><td>Research</td></tr></table>")]
    [InlineData("<table><tr><td><svg>Research</svg></td></tr></table>")]
    [InlineData("<table><tr><td>Research</td></tr><tr><td>x</td><td>y</td></tr></table>")]
    [InlineData("<table><tr><td>Research</td></tr></table><ol reversed=''><li>Step</li></ol>")]
    [InlineData("<table><tr><td>Research</td></tr></table><ol start='1' type='a'><li>Step</li></ol>")]
    [InlineData("<table><tr><td>&#x202e;Research</td></tr></table>")]
    [InlineData("<table><tr><td>\U000E0001Research</td></tr></table>")]
    public void UnsupportedAndAmbiguousFragmentsFallBackToSource(string source) =>
        Assert.Null(StaticHtmlDocument.Parse(source));

    [Fact]
    public void SourceCellRowAndColumnBudgetsFailClosed()
    {
        const string table = "<table><tr><td>Research</td></tr></table>";
        Assert.Null(StaticHtmlDocument.Parse(new string(' ', StaticHtmlDocument.MaximumCharacters) + table));
        Assert.Null(StaticHtmlDocument.Parse("<table><tr><td>" + new string('a', 513) + "</td></tr></table>"));
        Assert.Null(StaticHtmlDocument.Parse("<table>" + string.Concat(Enumerable.Repeat("<tr><td>x</td></tr>", 33)) + "</table>"));
        Assert.Null(StaticHtmlDocument.Parse("<table><tr>" + string.Concat(Enumerable.Repeat("<td>x</td>", 13)) + "</tr></table>"));
    }
}
