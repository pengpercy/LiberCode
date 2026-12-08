using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ReadableSyntaxPresentationBoundaryTests
{
    [Fact]
    public void AMarkdownDiffFenceStylesHeadersAndChangedRowsWithoutChangingSourceSpans()
    {
        const string source = "--- a/sample.ts\n+++ b/sample.ts\n@@ -1 +1 @@\n-const value = 1;\n+const value = 2;\n unchanged\n";
        var actual = MarkdownCodeHighlight.Tokenize("diff", source)
            .Select(span => (source.Substring(span.Start, span.Length), span.Tone));

        Assert.Equal(new[]
        {
            ("--- a/sample.ts", MarkdownCodeTone.Type),
            ("+++ b/sample.ts", MarkdownCodeTone.Type),
            ("@@ -1 +1 @@", MarkdownCodeTone.Type),
            ("-const value = 1;", MarkdownCodeTone.Removed),
            ("+const value = 2;", MarkdownCodeTone.Added)
        }, actual);
    }
}
