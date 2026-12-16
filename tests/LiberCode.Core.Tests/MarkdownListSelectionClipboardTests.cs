using System.Xml.Linq;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownListSelectionClipboardTests
{
    [Fact]
    public void EmitsRealNumberedAncestryAndOnlyEncodedSelectedLiteral()
    {
        var payload = MarkdownListSelectionClipboard.Format(
        [
            new("Deeper & \"safe\"", [2, 2]),
            new("After.", null)
        ])!.Value;
        Assert.Equal("2. 2. Deeper &amp; \"safe\"\n\nAfter.", payload.Text);
        var root = XElement.Parse("<root>" + payload.Html + "</root>");
        Assert.Equal(new[] { "ol", "p" }, root.Elements().Select(e => e.Name.LocalName));
        var outer = Assert.Single(root.Elements("ol"));
        Assert.Equal("2", (string?)outer.Attribute("start"));
        var inner = Assert.Single(Assert.Single(outer.Elements("li")).Elements("ol"));
        Assert.Equal("2", (string?)inner.Attribute("start"));
        var leaf = Assert.Single(inner.Elements("li"));
        Assert.Equal("Deeper & \"safe\"", leaf.Value);
        Assert.Empty(leaf.Elements());
        Assert.Equal("After.", Assert.Single(root.Elements("p")).Value);
        Assert.DoesNotContain("Outer", payload.Html);
        Assert.Contains("&amp;", payload.Html);
        Assert.Null(MarkdownListSelectionClipboard.Format([new("<script>alert(1)</script>", [1])]));
        Assert.Null(MarkdownListSelectionClipboard.Format([new("x", [1, 2]), new("y", [3])]));
    }

    [Fact]
    public void AuthoredNumberResetsAndUnorderedItemsKeepSemanticMarkup()
    {
        const string authored = "1. A\n2. B\n7. C\n8. D";
        var range = MarkdownListSelectionClipboard.FormatAuthored(authored,
            authored.IndexOf('B'), authored.IndexOf('C') + 1)!.Value;
        Assert.Equal("2. B\n7. C", range.Text);
        var ordered = XElement.Parse(range.Html);
        Assert.Equal("ol", ordered.Name.LocalName);
        Assert.Equal("2", (string?)ordered.Attribute("start"));
        Assert.Equal(new[] { ("2", "B"), ("7", "C") }, ordered.Elements("li").Select(e => ((string)e.Attribute("value")!, e.Value)));
        Assert.Null(MarkdownListSelectionClipboard.FormatAuthored(authored, authored.IndexOf('B'), authored.IndexOf('C')));

        var unordered = MarkdownListSelectionClipboard.Format([new("Configure", [null]), new("Deploy", [null])])!.Value;
        Assert.Equal("- Configure\n- Deploy", unordered.Text);
        var bullets = XElement.Parse(unordered.Html);
        Assert.Equal("ul", bullets.Name.LocalName);
        Assert.Equal(new[] { "Configure", "Deploy" }, bullets.Elements("li").Select(e => e.Value));
        Assert.Empty(bullets.Descendants().Attributes());
    }
}
