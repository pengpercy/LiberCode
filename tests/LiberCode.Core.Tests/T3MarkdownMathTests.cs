using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3MarkdownMathTests
{
    [Theory]
    [InlineData("$x^2$", "x^2", false)]
    [InlineData(@"\(y_1\)", "y_1", false)]
    [InlineData("$$a+b$$", "a+b", true)]
    [InlineData(@"\[c\]", "c", true)]
    [InlineData(@"$a\$b$", @"a\$b", false)]
    [InlineData(@"\(\left(x\right)\)", @"\left(x\right)", false)]
    public void PairedDelimiterKeepsTexAndKind(string source, string tex, bool display)
    {
        Assert.True(TranscriptMarkdown.TryReadNativeMath(source, 0, out var token));
        Assert.Equal(new TranscriptMarkdown.NativeMath(tex, display, source.Length), token);
        Assert.Equal(tex, ThreadFind.VisibleMarkdown(source));
    }

    [Theory]
    [InlineData("It costs $5 and $10.")]
    [InlineData("Budget $5-$10 per seat, or $20,000-$30,000 a year.")]
    [InlineData("Plans are $5/$10 monthly.")]
    [InlineData("Pay $5,$10 now.")]
    [InlineData("Run $browser then $deploy on it.")]
    [InlineData("Set $HOME before running.")]
    [InlineData("Set $HOME,$PATH before running.")]
    [InlineData("Set $HOME, $PATH before running.")]
    [InlineData("Set $HOME,$_PATH before running.")]
    [InlineData("Set $home,$path before running.")]
    [InlineData("Set $HOME,${PATH} before running.")]
    [InlineData("Set $HOME,$? before running.")]
    [InlineData("Set $HOME,$@ before running.")]
    [InlineData("Set $HOME,$(pwd) before running.")]
    [InlineData("Pay $1,000,$2,000 now.")]
    public void PricesShellVariablesAndSkillTokensStayProse(string source)
    {
        for (var start = 0; start < source.Length; start++)
            Assert.False(TranscriptMarkdown.TryReadNativeMath(source, start, out _));
        Assert.Equal(source, ThreadFind.VisibleMarkdown(source));
    }

    [Theory]
    [InlineData(@"As shown in \[1\] and \[2, 3\].", "As shown in [1] and [2, 3].")]
    [InlineData(@"Escaped \$x\$ stays.", "Escaped $x$ stays.")]
    [InlineData(@"Escaped \\(x\\) stays.", @"Escaped \(x\) stays.")]
    [InlineData(@"Energy \(E = mc", "Energy (E = mc")]
    [InlineData("$$E=mc^2", "$$E=mc^2")]
    [InlineData(@"Set $TOKEN, then open [users](https://example.invalid/users?$select=id).", "Set $TOKEN, then open users.")]
    [InlineData(@"Open https://example.invalid/$x$ there.", @"Open https://example.invalid/$x$ there.")]
    public void SearchKeepsInertSyntaxAndPartialStreamingSource(string source, string visible) =>
        Assert.Equal(visible, ThreadFind.VisibleMarkdown(source));
    [Fact]
    public void StandaloneDisplayMathProjectsAsOneInertSearchBlock()
    {
        Assert.Equal([@"\frac{a}{b}"], ThreadFind.VisibleMarkdownBlocks("$$\n" + @"\frac{a}{b}" + "\n$$"));
        Assert.Equal(["Where", @"\begin{aligned} a &= b \\ c &= d \end{aligned}", "holds."],
            ThreadFind.VisibleMarkdownBlocks("Where\n" + @"\[" + "\n" +
                @"\begin{aligned} a &= b \\ c &= d \end{aligned}" + "\n" + @"\]" + "\nholds."));
        Assert.Equal(["x\n- y\n# z", "after"],
            ThreadFind.VisibleMarkdownBlocks(@"\[" + "\nx\n- y\n# z\n" + @"\]" + "\nafter"));
        Assert.Equal(["$$\n$x$\n$$", "It costs $5 and $10."],
            ThreadFind.VisibleMarkdownBlocks("```\n$$\n$x$\n$$\n```\nIt costs $5 and $10."));
        Assert.False(TranscriptMarkdown.TryReadNativeDisplayMath(["$$", "x"], 0, out _, out _));
        Assert.False(TranscriptMarkdown.TryReadNativeDisplayMath(["$$", new string('x', 4097), "$$"], 0, out _, out _));
    }
}
