using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3BrowserPreviewTextBoundaryTests
{
    [Fact]
    public void ReplacementPreviewBytesPreserveMixedCrlfAndLfWithoutReusingThePriorText()
    {
        const string original = "const server = 1;\n";
        const string replacement = "const server = 2;\r\nconst port = 3;\n";

        var first = PreviewTextDecoder.Decode(Encoding.UTF8.GetBytes(original));
        var second = PreviewTextDecoder.Decode(Encoding.UTF8.GetBytes(replacement));

        Assert.Equal(new DecodedPreviewText(original, false), first);
        Assert.Equal(new DecodedPreviewText(replacement, false), second);
    }

    [Fact]
    public void CompleteReadRetainsTheExactCrOnlyMarkdownInsteadOfDisplayedRows()
    {
        var markdown = "first\r\r# " + string.Concat(Enumerable.Repeat("x\r\r# ", 2_000)) + "end";
        var snapshot = PreviewTextDecoder.Decode(Encoding.UTF8.GetBytes(markdown));

        Assert.Equal(new DecodedPreviewText(markdown, false), snapshot);
        Assert.DoesNotContain('\n', snapshot.Text);
        Assert.StartsWith("first\r\r# ", snapshot.Text);
        Assert.EndsWith("# end", snapshot.Text);
    }
}
