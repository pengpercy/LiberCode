using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SavedNotebookHtmlPngTests
{
    private const string NativePng =
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAABHNCSVQICAgIfAhkiAAAABZJREFUCJljFOs/+Z+BgYGBiQEK4AwAOmACc5uBVXEAAAAASUVORK5CYII=";
    private const string Table = "<table><tr><td>retained caption</td></tr></table>";
    private static string Image(string b64 = NativePng) => $"<img src=\"data:image/png;base64,{b64}\">";
    private static string Html(string b64 = NativePng) => Table + Image(b64);

    [Theory]
    [InlineData(null)]
    [InlineData("display_data")]
    [InlineData("execute_result")]
    public void FrozenLiteralHtmlVariantPreservesSourceAndAdmitsCanonicalNativePixels(string? type)
    {
        var html = Html();
        var result = Parse(HtmlOutput(html, type));
        var plot = Assert.Single(result.Plots);
        Assert.Equal((1, 1), (plot.Cell, plot.Output));
        Assert.Equal((2, 3), (plot.Image.Width, plot.Image.Height));
        Assert.Equal(new RasterDimensions(2, 3), RasterHeaderDimensions.Read(plot.Image.Bytes.Span));
        Assert.True(plot.Image.Bytes.Span.IndexOf("sBIT"u8) < 0);
        Assert.True(DocxEmbeddedPngs.TrySanitize(plot.Image.Bytes.Span, 4 * 1024 * 1024, 512 * 1024, default,
            out _, out _, out _));
        Assert.False(result.HasOmittedPlots);
        AssertSource(result, html);
    }

    [Fact]
    public void FrozenHugeHeaderWithValidCrcIsOmittedWithoutLosingHtmlCaption()
    {
        var bytes = Convert.FromBase64String(NativePng);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), 12000);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), 12000);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(29), Crc(bytes.AsSpan(12, 17)));
        var oversized = Html(Convert.ToBase64String(bytes));
        var result = Parse(HtmlOutput(Html()), HtmlOutput(oversized));
        Assert.Equal((2, 3), (Assert.Single(result.Plots).Image.Width, result.Plots[0].Image.Height));
        Assert.True(result.HasOmittedPlots);
        Assert.Equal(new[] { Html(), oversized }, result.Cells[0].Outputs.Select(output => output.Text));
    }

    [Theory]
    [InlineData("script")]
    [InlineData("style")]
    [InlineData("iframe")]
    [InlineData("comment")]
    [InlineData("base")]
    [InlineData("link")]
    [InlineData("table-attribute")]
    [InlineData("hidden-cell")]
    [InlineData("nested")]
    [InlineData("two-tables")]
    [InlineData("two-images")]
    [InlineData("trailing-tag")]
    [InlineData("image-attribute")]
    [InlineData("srcset")]
    [InlineData("duplicate-src")]
    [InlineData("single-quoted")]
    [InlineData("unquoted")]
    [InlineData("entity-src")]
    [InlineData("encoded-base64")]
    [InlineData("external-src")]
    [InlineData("jpeg")]
    [InlineData("svg")]
    [InlineData("uppercase-image")]
    [InlineData("wrapped-base64")]
    [InlineData("invalid-base64")]
    [InlineData("noncanonical-padding")]
    [InlineData("broken-crc")]
    [InlineData("ragged")]
    [InlineData("empty-table")]
    [InlineData("raw-entity")]
    [InlineData("control-caption")]
    [InlineData("format-caption")]
    [InlineData("replacement-caption")]
    [InlineData("line-separator-caption")]
    [InlineData("paragraph-separator-caption")]
    [InlineData("nested-section")]
    [InlineData("cell-513")]
    [InlineData("row-33")]
    [InlineData("cols-13")]
    [InlineData("cells-264")]
    [InlineData("prefix-overlimit")]
    public void UnsafeAmbiguousOrOutsideLiteralGrammarNeverProducesAPlot(string kind)
    {
        var good = Html();
        var html = kind switch
        {
            "script" => "<script>x</script>" + good,
            "style" => "<style>td{display:none}</style>" + good,
            "iframe" => "<iframe src=\"https://example.invalid/\"></iframe>" + good,
            "comment" => "<!-- x -->" + good,
            "base" => "<base href=\"https://example.invalid/\">" + good,
            "link" => "<link href=\"https://example.invalid/\">" + good,
            "table-attribute" => good.Replace("<table>", "<table class=\"x\">"),
            "hidden-cell" => good.Replace("<td>", "<td hidden>"),
            "nested" => good.Replace("retained caption", "<b>retained caption</b>"),
            "two-tables" => Table + good,
            "two-images" => good + Image(),
            "trailing-tag" => good + "<p>x</p>",
            "image-attribute" => good.Replace("\">", "\" alt=\"caption\">"),
            "srcset" => good.Replace("\">", "\" srcset=\"https://example.invalid/\">"),
            "duplicate-src" => good.Replace("\">", "\" src=\"https://example.invalid/\">"),
            "single-quoted" => good.Replace('"', '\''),
            "unquoted" => good.Replace("\"", ""),
            "entity-src" => good.Replace("data:", "data&#58;"),
            "encoded-base64" => good.Replace(NativePng, "&#105;" + NativePng[1..]),
            "external-src" => Table + "<img src=\"https://example.invalid/figure.png\">",
            "jpeg" => good.Replace("image/png", "image/jpeg"),
            "svg" => good.Replace("image/png", "image/svg+xml"),
            "uppercase-image" => good.Replace("<img", "<IMG"),
            "wrapped-base64" => Html(NativePng[..8] + "\r\n" + NativePng[8..]),
            "invalid-base64" => Html("invalid!"),
            "noncanonical-padding" => Html("AB=="),
            "broken-crc" => Html(Convert.ToBase64String(Convert.FromBase64String(NativePng)
                .Select((value, index) => index == 29 ? (byte)(value ^ 1) : value).ToArray())),
            "ragged" => good.Replace("</table>", "<tr><td>one</td><td>two</td></tr></table>"),
            "empty-table" => "<table></table>" + Image(),
            "raw-entity" => good.Replace("retained caption", "retained &amp; caption"),
            "control-caption" => good.Replace("retained caption", "retained\u0001caption"),
            "format-caption" => good.Replace("retained caption", "retained\u202ecaption"),
            "replacement-caption" => good.Replace("retained caption", "retained\ufffdcaption"),
            "line-separator-caption" => good.Replace("retained caption", "retained\u2028caption"),
            "paragraph-separator-caption" => good.Replace("retained caption", "retained\u2029caption"),
            "nested-section" => good.Replace("<tr>", "<tbody><tr>").Replace("</tr>", "</tr></tbody>"),
            "cell-513" => good.Replace("retained caption", new string('x', 513)),
            "row-33" => "<table>" + string.Concat(Enumerable.Repeat("<tr><td>x</td></tr>", 33)) + "</table>" + Image(),
            "cols-13" => "<table><tr>" + string.Concat(Enumerable.Repeat("<td>x</td>", 13)) + "</tr></table>" + Image(),
            "cells-264" => "<table>" + string.Concat(Enumerable.Repeat("<tr>" +
                string.Concat(Enumerable.Repeat("<td>x</td>", 12)) + "</tr>", 22)) + "</table>" + Image(),
            "prefix-overlimit" => new string(' ', 64 * 1024) + good,
            _ => throw new ArgumentException(nameof(kind))
        };
        var result = Parse(HtmlOutput(html));
        Assert.Empty(result.Plots);
        AssertSource(result, html);
    }

    [Theory]
    [InlineData("duplicate-data")]
    [InlineData("duplicate-html")]
    [InlineData("duplicate-output-type")]
    [InlineData("unsupported-output-type")]
    [InlineData("mixed-direct")]
    public void DuplicateOrMixedMimeAndDisplayIdentityIsRefused(string kind)
    {
        var quoted = JsonSerializer.Serialize(Html());
        var png = JsonSerializer.Serialize(NativePng);
        var data = "{\"text/html\":" + quoted + "}";
        var output = kind switch
        {
            "duplicate-data" => "{\"data\":" + data + ",\"data\":" + data + "}",
            "duplicate-html" => "{\"data\":{\"text/html\":" + quoted + ",\"text/html\":" + quoted + "}}",
            "duplicate-output-type" => "{\"output_type\":\"display_data\",\"output_type\":\"display_data\",\"data\":" + data + "}",
            "unsupported-output-type" => "{\"output_type\":\"stream\",\"data\":" + data + "}",
            "mixed-direct" => "{\"data\":{\"text/html\":" + quoted + ",\"image/png\":" + png + "}}",
            _ => throw new ArgumentException(nameof(kind))
        };
        var result = Parse(output);
        Assert.Empty(result.Plots);
        Assert.True(result.HasOmittedPlots);
        AssertSource(result, Html());
    }

    [Fact]
    public void ArrayHtmlStaysSourceOnlyAndOrdinaryHtmlDoesNotConsumeAttempts()
    {
        var array = JsonSerializer.Serialize(new { data = new Dictionary<string, object>
            { ["text/html"] = new[] { Table, Image() } } });
        var result = Parse(array, HtmlOutput("<p>ordinary</p>"), HtmlOutput(Html()), Direct(NativePng),
            HtmlOutput(Html()), Direct(NativePng));
        Assert.Equal(new[] { 3, 4, 5, 6 }, result.Plots.Select(plot => plot.Output));
        Assert.False(result.HasOmittedPlots);
        Assert.Equal(Html(), result.Cells[0].Outputs[0].Text);
        Assert.Equal("<p>ordinary</p>", result.Cells[0].Outputs[1].Text);
    }

    [Fact]
    public void OneAttemptBudgetIsSharedWithDirectPngIncludingUnsafeHtmlCandidates()
    {
        var result = Parse(HtmlOutput(Table + Image("invalid!")), Direct(NativePng),
            HtmlOutput(Html()), Direct(NativePng), HtmlOutput(Html()));
        Assert.Equal(new[] { 2, 3, 4 }, result.Plots.Select(plot => plot.Output));
        Assert.True(result.HasOmittedPlots);
        Assert.Equal(5, result.Cells[0].Outputs.Count);
    }

    [Fact]
    public void FailedHtmlDecodeAndDirectDecodeShareOneAggregateInputBudget()
    {
        var result = Parse(Direct(Convert.ToBase64String(new byte[512 * 1024])),
            HtmlOutput(Html(Convert.ToBase64String(new byte[120 * 1024]))),
            Direct(Convert.ToBase64String(new byte[392 * 1024])), Direct(NativePng));
        Assert.Empty(result.Plots);
        Assert.True(result.HasOmittedPlots);
        Assert.Equal(4, result.Cells[0].Outputs.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HTMLAndDirectPngShareTheSameDecodedPixelBudget(bool htmlFirst)
    {
        var large = Convert.ToBase64String(GrayPng(2048, 2048));
        var result = htmlFirst ? Parse(HtmlOutput(Html(large)), Direct(NativePng))
            : Parse(Direct(large), HtmlOutput(Html()));
        var plot = Assert.Single(result.Plots);
        Assert.Equal((2048, 2048), (plot.Image.Width, plot.Image.Height));
        Assert.True(result.HasOmittedPlots);
        Assert.Equal(2, result.Cells[0].Outputs.Count);
    }

    [Fact]
    public void InvalidUtf16IsNotAValidLiteralNotebookCaption()
    {
        Assert.False(StaticHtmlDocument.IsNotebookPlotTable(Table.Replace("retained caption", "\ud800")));
    }

    [Fact]
    public void OversizedRawHtmlRetainsExistingWholeSegmentRefusal()
    {
        var html = Html(new string('A', SavedNotebookPreview.MaximumSegmentChars));
        var error = Assert.Throws<InvalidDataException>(() => Parse(HtmlOutput(html)));
        Assert.Equal("notebook-cell-too-large", error.Message);
    }

    private static void AssertSource(SavedNotebookDocument result, string html)
    {
        var output = Assert.Single(result.Cells[0].Outputs);
        Assert.Equal(SavedNotebookOutputKind.HtmlSource, output.Kind);
        Assert.Equal(html, output.Text);
    }

    private static string HtmlOutput(string html, string? kind = null)
    {
        var value = new Dictionary<string, object>
        {
            ["data"] = new Dictionary<string, string> { ["text/html"] = html, ["text/plain"] = "retained caption" }
        };
        if (kind is not null) value["output_type"] = kind;
        return JsonSerializer.Serialize(value);
    }

    private static string Direct(string b64) => JsonSerializer.Serialize(new
    {
        data = new Dictionary<string, string> { ["image/png"] = b64, ["text/plain"] = "retained caption" }
    });

    private static SavedNotebookDocument Parse(params string[] outputs) =>
        SavedNotebookPreview.Parse(Encoding.UTF8.GetBytes("{\"nbformat\":4,\"cells\":[{\"cell_type\":\"code\",\"outputs\":[" +
            string.Join(',', outputs) + "]}]}"));

    private static byte[] GrayPng(int width, int height)
    {
        using var image = new MemoryStream();
        image.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)height);
        header[8] = 8;
        Chunk(image, "IHDR"u8, header);
        using var compressed = new MemoryStream();
        using (var zip = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[width + 1];
            for (var y = 0; y < height; y++) zip.Write(row);
        }
        Chunk(image, "IDAT"u8, compressed.ToArray());
        Chunk(image, "IEND"u8, []);
        return image.ToArray();
    }

    private static void Chunk(Stream target, ReadOnlySpan<byte> kind, ReadOnlySpan<byte> bytes)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)bytes.Length);
        target.Write(number);
        var payload = new byte[4 + bytes.Length];
        kind.CopyTo(payload);
        bytes.CopyTo(payload.AsSpan(4));
        target.Write(payload);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc(payload));
        target.Write(number);
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var value = uint.MaxValue;
        foreach (var b in bytes)
        {
            value ^= b;
            for (var bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) != 0 ? 0xEDB88320u : 0);
        }
        return ~value;
    }
}
