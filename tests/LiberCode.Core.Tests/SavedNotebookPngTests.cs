using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SavedNotebookPngTests
{
    [Fact]
    public void FrozenDirectPngVariantRetainsTinyPlotAndOversizeCaptionEvenWithValidHeaderCrc()
    {
        var small = MakePng(2, 3);
        var oversize = small.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(oversize.AsSpan(16), 12000);
        BinaryPrimitives.WriteUInt32BigEndian(oversize.AsSpan(20), 12000);
        BinaryPrimitives.WriteUInt32BigEndian(oversize.AsSpan(29), Crc(oversize.AsSpan(12, 17)));
        // Frozen :931 output data has no output_type field.
        var notebook = Parse(new { data = Data(small, "retained caption") },
            new { data = Data(oversize, "retained caption") });
        var plot = Assert.Single(notebook.Plots);
        Assert.Equal((1, 1), (plot.Cell, plot.Output));
        Assert.Equal((2, 3), (plot.Image.Width, plot.Image.Height));
        Assert.Equal(new RasterDimensions(2, 3), RasterHeaderDimensions.Read(plot.Image.Bytes.Span));
        Assert.True(notebook.HasOmittedPlots);
        Assert.Equal(new[] { "retained caption", "retained caption" },
            notebook.Cells.Single().Outputs.Select(output => output.Text));
        Assert.False(DocxEmbeddedPngs.TrySanitize(oversize, 4 * 1024 * 1024, 512 * 1024, default,
            out var rejected, out var w, out var h));
        Assert.True(rejected.IsEmpty);
        Assert.Equal((0, 0), (w, h));
    }

    [Theory]
    [InlineData("invalid-alphabet")]
    [InlineData("data-url")]
    [InlineData("noncanonical-padding")]
    [InlineData("non-string-array")]
    [InlineData("oversized-base64")]
    [InlineData("bad-crc")]
    [InlineData("html-precedence")]
    [InlineData("unsupported-type")]
    [InlineData("duplicate-image")]
    [InlineData("duplicate-data")]
    [InlineData("duplicate-output-type")]
    public void RefusesUnsupportedOrAmbiguousPngWithoutLosingExistingOutput(string kind)
    {
        var png = MakePng(2, 3);
        var b64 = Convert.ToBase64String(png);
        string json = kind switch
        {
            "invalid-alphabet" => Output("not!base64"),
            "data-url" => Output("data:image/png;base64," + b64),
            "noncanonical-padding" => Output("AB=="),
            "non-string-array" => Output(new object[] { b64, 4 }),
            "oversized-base64" => Output(new string('A', 700_000)),
            "bad-crc" => Output(Convert.ToBase64String(png.Select((b, i) => i == 29 ? (byte)(b ^ 1) : b).ToArray())),
            "html-precedence" => JsonSerializer.Serialize(new
            {
                output_type = "display_data", data = new Dictionary<string, object>
                {
                    ["image/png"] = b64, ["text/html"] = "<p>retained caption</p>", ["text/plain"] = "retained caption"
                }
            }),
            "unsupported-type" => "{\"output_type\":\"stream\",\"data\":{\"image/png\":" + JsonSerializer.Serialize(b64) +
                ",\"text/plain\":\"retained caption\"}}",
            "duplicate-image" => "{\"data\":{\"image/png\":" + JsonSerializer.Serialize(b64) + ",\"image/png\":" +
                JsonSerializer.Serialize(b64) + ",\"text/plain\":\"retained caption\"}}",
            "duplicate-data" => "{\"data\":{\"image/png\":" + JsonSerializer.Serialize(b64) +
                "},\"data\":{\"text/plain\":\"retained caption\"}}",
            "duplicate-output-type" => "{\"output_type\":\"stream\",\"output_type\":\"display_data\",\"data\":{\"image/png\":" +
                JsonSerializer.Serialize(b64) + ",\"text/plain\":\"retained caption\"}}",
            _ => throw new ArgumentException(nameof(kind))
        };
        var result = ParseRaw(json);
        Assert.Empty(result.Plots);
        Assert.True(result.HasOmittedPlots);
        Assert.Contains("retained caption", Assert.Single(result.Cells[0].Outputs).Text);
        if (kind == "html-precedence")
            Assert.Equal(SavedNotebookOutputKind.HtmlSource, result.Cells[0].Outputs[0].Kind);
    }

    [Fact]
    public void CanonicalWrappedArrayIsReadInSavedCellAndOutputOrder()
    {
        var png = MakePng(2, 3);
        var b64 = Convert.ToBase64String(png);
        var wrapped = new[] { b64[..8] + "\r\n", b64[8..] };
        var result = ParseRaw(Output(wrapped) + "," + Output(b64));
        Assert.Equal(2, result.Plots.Count);
        Assert.False(result.HasOmittedPlots);
        Assert.Equal(new[] { 1, 2 }, result.Plots.Select(plot => plot.Output));
        Assert.All(result.Plots, plot =>
            Assert.True(DocxEmbeddedPngs.TrySanitize(plot.Image.Bytes.Span, 4 * 1024 * 1024,
                512 * 1024, default, out _, out _, out _)));
    }

    [Fact]
    public void FourAttemptsIncludeInvalidCandidatesAndAreSharedAcrossCells()
    {
        var png = MakePng(2, 3);
        var valid = Data(png, "retained caption");
        var invalid = new Dictionary<string, string> { ["image/png"] = "invalid!", ["text/plain"] = "retained caption" };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            nbformat = 4,
            cells = new[]
            {
                new { cell_type = "code", outputs = new[] { new { data = invalid }, new { data = valid }, new { data = valid } } },
                new { cell_type = "code", outputs = new[] { new { data = valid }, new { data = valid } } }
            }
        });
        var result = SavedNotebookPreview.Parse(bytes);
        Assert.Equal(new[] { (1, 2), (1, 3), (2, 1) }, result.Plots.Select(plot => (plot.Cell, plot.Output)));
        Assert.True(result.HasOmittedPlots);
        Assert.Equal(5, result.Cells.Sum(cell => cell.Outputs.Count));
    }

    [Fact]
    public void InvalidDecodedCandidatesConsumeAggregateInputBudget()
    {
        var malformed = new byte[512 * 1024];
        var valid = MakePng(2, 3);
        var result = Parse(new { data = Data(malformed, "retained caption") },
            new { data = Data(malformed, "retained caption") }, new { data = Data(valid, "retained caption") });
        Assert.Empty(result.Plots);
        Assert.True(result.HasOmittedPlots);
        Assert.Equal(3, result.Cells[0].Outputs.Count);
    }

    [Fact]
    public void PixelBudgetIsSharedAcrossAdmittedPlots()
    {
        var large = MakePng(2048, 2048);
        var result = Parse(new { data = Data(large, "retained caption") },
            new { data = Data(MakePng(2, 3), "retained caption") });
        var plot = Assert.Single(result.Plots);
        Assert.Equal((2048, 2048), (plot.Image.Width, plot.Image.Height));
        Assert.True(result.HasOmittedPlots);
        Assert.Equal(2, result.Cells[0].Outputs.Count);
    }

    // Actual native Skia 3.119.4 encoder output for the original 2×3
    // RGBA/BGRA solid plot fixture. Both color types produce the same bytes.
    private const string NativeSkiaPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAABHNCSVQICAgIfAhkiAAAABZJREFUCJljFOs/+Z+BgYGBiQEK4AwAOmACc5uBVXEAAAAASUVORK5CYII=";

    [Fact]
    public void NativeSkiaSignificantBitsAreValidatedAndStrippedOnlyForNotebook()
    {
        var native = Convert.FromBase64String(NativeSkiaPng);
        Assert.False(DocxEmbeddedPngs.TrySanitize(native, 4 * 1024 * 1024, 512 * 1024, default,
            out _, out _, out _)); // existing DOCX admission remains unchanged
        var notebook = Parse(new { data = Data(native, "retained caption") });
        var plot = Assert.Single(notebook.Plots);
        Assert.False(notebook.HasOmittedPlots);
        Assert.Equal((2, 3), (plot.Image.Width, plot.Image.Height));
        Assert.True(plot.Image.Bytes.Span.IndexOf("sBIT"u8) < 0);
        // Canonical PNG is accepted even by the original stricter policy.
        Assert.True(DocxEmbeddedPngs.TrySanitize(plot.Image.Bytes.Span, 4 * 1024 * 1024,
            512 * 1024, default, out _, out _, out _));
        Assert.Equal("retained caption", Assert.Single(notebook.Cells[0].Outputs).Text);
    }

    [Theory]
    [InlineData("zero")]
    [InlineData("too-many-bits")]
    [InlineData("wrong-channel-count")]
    [InlineData("duplicate")]
    [InlineData("after-idat")]
    [InlineData("after-plte")]
    [InlineData("wrong-crc")]
    public void InvalidSignificantBitsNeverReachCanonicalNotebookOutput(string mode)
    {
        var source = Convert.FromBase64String(NativeSkiaPng);
        const int bitOffset = 33, bitLength = 16;
        using var png = new MemoryStream();
        png.Write(source.AsSpan(0, bitOffset));
        switch (mode)
        {
            case "zero": Chunk(png, "sBIT"u8, [0, 8, 8, 8]); break;
            case "too-many-bits": Chunk(png, "sBIT"u8, [9, 8, 8, 8]); break;
            case "wrong-channel-count": Chunk(png, "sBIT"u8, [8, 8, 8]); break;
            case "duplicate": png.Write(source.AsSpan(bitOffset, bitLength)); png.Write(source.AsSpan(bitOffset, bitLength)); break;
            case "after-idat":
                png.Write(source.AsSpan(bitOffset + bitLength, source.Length - bitOffset - bitLength - 12));
                png.Write(source.AsSpan(bitOffset, bitLength));
                png.Write(source.AsSpan(source.Length - 12));
                break;
            case "after-plte":
                Chunk(png, "PLTE"u8, [22, 143, 201]); png.Write(source.AsSpan(bitOffset, bitLength)); break;
            case "wrong-crc":
                var broken = source.AsSpan(bitOffset, bitLength).ToArray();
                broken[^1] ^= 1;
                png.Write(broken);
                break;
            default: throw new ArgumentException(nameof(mode));
        }
        if (mode != "after-idat") png.Write(source.AsSpan(bitOffset + bitLength));
        var result = Parse(new { data = Data(png.ToArray(), "retained caption") });
        Assert.Empty(result.Plots);
        Assert.True(result.HasOmittedPlots);
        Assert.Equal("retained caption", Assert.Single(result.Cells[0].Outputs).Text);
    }

    private static Dictionary<string, string> Data(byte[] png, string caption) =>
        new() { ["image/png"] = Convert.ToBase64String(png), ["text/plain"] = caption };

    private static SavedNotebookDocument Parse(params object[] outputs) =>
        SavedNotebookPreview.Parse(JsonSerializer.SerializeToUtf8Bytes(new
        {
            nbformat = 4, cells = new[] { new { cell_type = "code", source = "plot()", outputs } }
        }));

    private static string Output(object data) => JsonSerializer.Serialize(new
    {
        output_type = "display_data", data = new Dictionary<string, object>
        {
            ["image/png"] = data, ["text/plain"] = "retained caption"
        }
    });

    private static SavedNotebookDocument ParseRaw(string outputs) =>
        SavedNotebookPreview.Parse(Encoding.UTF8.GetBytes("{\"nbformat\":4,\"cells\":[{\"cell_type\":\"code\",\"outputs\":[" + outputs + "]}]}"));

    private static byte[] MakePng(int width, int height)
    {
        using var image = new MemoryStream();
        image.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)height);
        header[8] = 8; // gray, noninterlaced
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
        Span<byte> integer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(integer, (uint)bytes.Length);
        target.Write(integer);
        var payload = new byte[4 + bytes.Length];
        kind.CopyTo(payload);
        bytes.CopyTo(payload.AsSpan(4));
        target.Write(payload);
        BinaryPrimitives.WriteUInt32BigEndian(integer, Crc(payload));
        target.Write(integer);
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
