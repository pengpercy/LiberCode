using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3MarkdownCsvTests
{
    [Fact]
    public void VisibleTextNormalizesBreaksAndEscapesCommaAndQuotationMarks()
    {
        var rows = new[]
        {
            new[] { "Col A", "Col B" },
            new[] { "line 1\r\nline 2", "para 1\npara 2" },
            new[] { "visible", "a, b" },
            new[] { "  A \"quote\"\t with spaces  ", "" }
        };
        Assert.Equal("Col A,Col B\nline 1 line 2,para 1 para 2\nvisible,\"a, b\"\n\"A \"\"quote\"\" with spaces\",",
            MarkdownTableCsv.Serialize(rows));
        Assert.Equal("line 1\r\nline 2", rows[1][0]);
    }
}
