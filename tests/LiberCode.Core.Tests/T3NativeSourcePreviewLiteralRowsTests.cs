using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeSourcePreviewLiteralRowsTests
{
    // Frozen T3 apps/mobile/src/features/files/source-file-document.test.ts:4.
    [Fact]
    public void KeepsLeadingBlankIndentationAndMarkupAsOrdinarySourceCharacters()
    {
        const string literal = "<fixture> &amp; 😀\u00a0end\u2028still here\u2029and here";
        const string source = "\n\tlead\r\n" + literal + "\r";
        var decoded = PreviewTextDecoder.Decode(Encoding.UTF8.GetBytes(source));
        Assert.Equal(new[] { "", "\tlead", literal, "" }, PreviewTextDecoder.SplitSourceLines(decoded.Text));
        Assert.Equal(source, decoded.Text);
    }
}
