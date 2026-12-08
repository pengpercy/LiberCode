using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

// Frozen T3 15a3ce8 apps/web/src/components/files/FilePreviewPanel.test.ts:104–154.
public sealed class T3RtfTextPreviewParityTests
{
    [Fact]
    public void HidesDestinationsAndKeepsFieldResultsInert()
    {
        var source = """{\rtf1\ansi{\fonttbl{\f0 Hidden font;}}Hello \b bold\b0\par Unicode: \u945?{\*\unknown hidden\_\emspace\zwj}{\field{\*\fldinst HYPERLINK "https://example.com"}{\fldrslt visible}}}""";
        var parsed = Read(source);
        Assert.Equal("Hello boldUnicode: αvisible", string.Concat(parsed.Runs.Where(run => run.Text != "\n").Select(run => run.Text)));
        Assert.Single(parsed.Runs, run => run == new DocumentTextRun("bold", DocumentTextMarks.Bold));
        Assert.DoesNotContain("https:", string.Concat(parsed.Runs.Select(run => run.Text)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{\rtf1\ansi\b \uc0\u55357 \u56960  Launch\b0  \i\uc1\u-10187?\u-8904?\i0}""", "<strong>🚀 Launch</strong> <em>𝔸</em>")]
    [InlineData("""{\rtf1\b\uc1\u-10179\_\uc0\u-8576 }""", "<strong>🚀</strong>")]
    [InlineData("""{\rtf1\ansi\uc11\u945abcdefghijkZ}""", "αZ")]
    [InlineData("{\\rtf1\\b A\\u66\\\nC\\par D}", "<strong>ABC</strong><br><strong>D</strong>")]
    [InlineData("""{\rtf1\ansi{\ul single} {\uldb double\uldb0  plain} {\ulw words} {\uld dotted} {\ulwave wave} {\ulc1 color}}""",
        "<u>single</u> <u>double</u> plain <u>words</u> <u>dotted</u> <u>wave</u> color")]
    [InlineData("""{\rtf1\ansi{\strike old} \strike on\strike0  off \striked1 dbl\striked0  plain x\super 2\nosupersub+H\sub 2\super+\nosupersub O {\sub scoped} \strike\super both\plain  reset}""",
        "<s>old</s> <s>on</s> off <s>dbl</s> plain x<sup>2</sup>+H<sub>2</sub><sup>+</sup>O <sub>scoped</sub> <sup><s>both</s></sup> reset")]
    public void PreservesTheExactInertFormattingFromT3Fixture(string source, string expected) =>
        Assert.Equal(expected, RenderForComparison(Read(source)));

    [Fact]
    public void BinaryPrivateDestinationsAndEscapedByteDoNotBecomeControls()
    {
        const string input = """{\rtf1\ansi A{\object{\objdata\bin4 {}\X}\plain never}{\v hidden}Z\'80 <markup>}""";
        Assert.Equal("AZ€ <markup>", string.Concat(Read(input).Runs.Select(run => run.Text)));
        Assert.All(Read(input).Runs, run => Assert.Equal(DocumentTextMarks.None, run.Marks));
    }

    [Theory]
    [InlineData("""{\rtf1\ansi\bin999{Z}""")]
    [InlineData("""{\rtf1\ansi\'q9}""")]
    [InlineData("""{\rtf1 Good}unexpected""")]
    [InlineData("""{\rtf1{unclosed}""")]
    public void RejectsBrokenLengthEscapesAndTrailingData(string invalid) =>
        Assert.Throws<InvalidDataException>(() => Read(invalid));

    [Fact]
    public void RejectsExcessiveNestingAndInputBeforeReturningContent()
    {
        Assert.Throws<InvalidDataException>(() => Read("{\\rtf1" + new string('{', 97) + "x" + new string('}', 98)));
        Assert.Throws<InvalidDataException>(() => RtfTextPreview.Parse(new byte[RtfTextPreview.MaximumBytes + 1]));
        Assert.Throws<NotSupportedException>(() => Read("{\\rtf1\\ansicpg54936 Fresh}"));
    }

    private static StyledTextDocument Read(string text) => RtfTextPreview.Parse(Encoding.ASCII.GetBytes(text));
    // Test-only serialization. The production model contains inert text and marks, not HTML.
    private static string RenderForComparison(StyledTextDocument document) => string.Concat(document.Runs.Select(run =>
    {
        if (run.Text == "\n") return "<br>";
        var text = run.Text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);
        foreach (var (mark, tag) in new (DocumentTextMarks, string)[] { (DocumentTextMarks.Bold, "strong"), (DocumentTextMarks.Italic, "em"),
            (DocumentTextMarks.Underline, "u"), (DocumentTextMarks.Strike, "s"), (DocumentTextMarks.Superscript, "sup"), (DocumentTextMarks.Subscript, "sub") })
            if ((run.Marks & mark) != 0) text = $"<{tag}>{text}</{tag}>";
        return text;
    }));
}
