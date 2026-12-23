using System.Buffers.Binary;
using System.IO.Compression;
using System.Xml.Linq;

namespace LiberCode.Core.Preview;

internal static class DocxEmbeddedPngs
{
    private const int MaxImages = 4, MaxImageBytes = 512 * 1024, MaxTotalBytes = 1024 * 1024;
    // Office caps one image at 16,777,216 pixels; this native multi-image preview uses
    // a stricter aggregate budget, including retained bitmap memory.
    private const int MaxTotalPixels = 4 * 1024 * 1024, MaxChunks = 256, MaxDimension = 8192;
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace WP = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Package = "http://schemas.openxmlformats.org/package/2006/relationships";

    internal static (IReadOnlyList<DocxEmbeddedPngPreview> Pngs, bool Omitted) Read(XElement body, XElement? relationships,
        LocalArchivePreview archive, IReadOnlyDictionary<string, LocalArchiveEntry> files, CancellationToken token)
    {
        // Only direct body paragraphs and inline pictures; unsupported body drawings
        // are represented by the same coarse omission notice, without following links.
        var drawings = body.Elements(W + "p").Elements(W + "r").Elements(W + "drawing");
        var ids = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (relationships is not null)
        foreach (var rel in relationships.Elements(Package + "Relationship"))
        {
            token.ThrowIfCancellationRequested();
            if ((string?)rel.Attribute("Id") is not { Length: > 0 and <= 128 } id) continue;
            var path = (string?)rel.Attribute("Type") == R.NamespaceName + "/image" &&
                       (string?)rel.Attribute("TargetMode") is null or "Internal"
                ? MemberPath((string?)rel.Attribute("Target")) : null;
            if (!ids.TryAdd(id, path)) ids[id] = null;
        }

        var images = new List<DocxEmbeddedPngPreview>(MaxImages);
        var pixelsLeft = MaxTotalPixels;
        // Failed candidates consume the same byte budget as successful candidates.
        var bytesLeft = MaxTotalBytes;
        var normalizedBytesLeft = MaxTotalBytes;
        var attemptsLeft = MaxImages;
        var omitted = false;
        foreach (var drawing in drawings)
        {
            token.ThrowIfCancellationRequested();
            if (attemptsLeft == 0) { omitted = true; break; }
            attemptsLeft--;
            var blip = drawing.Element(WP + "inline")?.Element(A + "graphic")?.Element(A + "graphicData")
                ?.Element(Pic + "pic")?.Element(Pic + "blipFill")?.Element(A + "blip");
            if (blip?.Attribute(R + "link") is not null ||
                (string?)blip?.Attribute(R + "embed") is not { Length: > 0 and <= 128 } id ||
                !ids.TryGetValue(id, out var path) || path is null || !files.TryGetValue(path, out var entry) ||
                entry.Size is <= 0 or > MaxImageBytes || entry.Size > bytesLeft)
            {
                omitted = true;
                continue;
            }
            bytesLeft -= entry.Size;
            if (archive.ReadEntry(path, out var bytes, token) != LocalArchiveEntryResult.Available ||
                !TrySanitize(bytes.Span, pixelsLeft, Math.Min(MaxImageBytes, normalizedBytesLeft), token,
                    out var canonical, out var width, out var height))
            {
                omitted = true;
                continue;
            }
            pixelsLeft -= width * height;
            normalizedBytesLeft -= canonical.Length;
            images.Add(new(canonical, width, height));
        }
        return (images.AsReadOnly(), omitted);
    }

    private static string? MemberPath(string? target)
    {
        if (target is not { Length: > 10 and <= 70 } || !target.StartsWith("media/", StringComparison.Ordinal) ||
            !target.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return null;
        foreach (var c in target.AsSpan(6, target.Length - 10))
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')) return null;
        return "word/" + target;
    }

    internal static bool TrySanitize(ReadOnlySpan<byte> bytes, int pixelBudget, int outputBudget,
        CancellationToken token, out ReadOnlyMemory<byte> canonical, out int width, out int height,
        bool allowSignificantBits = false)
    {
        canonical = default;
        width = height = 0;
        if (bytes.Length < 45 || BinaryPrimitives.ReadUInt64BigEndian(bytes) != 0x89504E470D0A1A0AUL ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]) != 13 || !bytes[12..16].SequenceEqual("IHDR"u8))
            return false;
        var w = BinaryPrimitives.ReadUInt32BigEndian(bytes[16..]);
        var h = BinaryPrimitives.ReadUInt32BigEndian(bytes[20..]);
        if (w is 0 or > MaxDimension || h is 0 or > MaxDimension || (ulong)w * h > (uint)pixelBudget ||
            bytes[26] != 0 || bytes[27] != 0 || bytes[28] != 0) return false; // no interlace
        var depth = bytes[24];
        var color = bytes[25];
        var channels = color switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        if (channels == 0 || (color switch
            {
                0 => depth is not (1 or 2 or 4 or 8 or 16),
                3 => depth is not (1 or 2 or 4 or 8),
                _ => depth is not (8 or 16)
            })) return false;

        using var compressed = new MemoryStream();
        var paletteEntries = 0;
        ReadOnlySpan<byte> palette = default, transparency = default;
        var seenData = false;
        var fixedChunks = new HashSet<uint>();
        var offset = 8;
        var chunks = 0;
        while (offset <= bytes.Length - 12 && ++chunks <= MaxChunks)
        {
            token.ThrowIfCancellationRequested();
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
            if (length > (uint)(bytes.Length - offset - 12)) return false;
            var chunk = bytes.Slice(offset + 4, (int)length + 4);
            var type = chunk[..4];
            var data = chunk[4..];
            offset += 12 + (int)length;
            if (Crc(chunk) != BinaryPrimitives.ReadUInt32BigEndian(bytes[(offset - 4)..])) return false;

            if (chunks == 1) continue; // validated exact IHDR and dimensions above
            if (type.SequenceEqual("IEND"u8))
            {
                if (!seenData || length != 0 || offset != bytes.Length) return false;
                var rowBytes = ((int)w * channels * depth + 7) / 8;
                if (!WriteCanonicalPng(compressed, bytes[16..29], palette, transparency, rowBytes, (int)w,
                        (int)h, color == 3 ? paletteEntries : 0, depth, outputBudget, token, out canonical))
                    return false;
                (width, height) = ((int)w, (int)h);
                return true;
            }
            if (type.SequenceEqual("IDAT"u8))
            {
                if (color == 3 && paletteEntries == 0) return false;
                seenData = true;
                compressed.Write(data);
                continue;
            }
            if (seenData) return false;

            if (type.SequenceEqual("PLTE"u8))
            {
                if (paletteEntries != 0 || !transparency.IsEmpty || color is 0 or 4 || length == 0 ||
                    length > 768 || length % 3 != 0 || color == 3 && length / 3 > (1u << depth)) return false;
                paletteEntries = (int)length / 3;
                palette = data;
            }
            else if (allowSignificantBits && type.SequenceEqual("sBIT"u8))
            {
                // Saved notebook PNGs commonly carry this fixed-size Skia
                // metadata. Validate exactly once before PLTE/IDAT and strip
                // it from the canonical output; DOCX policy stays unchanged.
                var significantChannels = color == 3 ? 3 : channels;
                var significantDepth = color == 3 ? 8 : depth;
                if (paletteEntries != 0 || data.Length != significantChannels ||
                    !fixedChunks.Add(BinaryPrimitives.ReadUInt32BigEndian(type))) return false;
                foreach (var bit in data)
                    if (bit == 0 || bit > significantDepth) return false;
            }
            else if (type.SequenceEqual("tRNS"u8))
            {
                var sampleMax = (1u << depth) - 1;
                if (!transparency.IsEmpty || !(color switch
                {
                    0 => length == 2 && BinaryPrimitives.ReadUInt16BigEndian(data) <= sampleMax,
                    2 => length == 6 && BinaryPrimitives.ReadUInt16BigEndian(data) <= sampleMax &&
                        BinaryPrimitives.ReadUInt16BigEndian(data[2..]) <= sampleMax &&
                        BinaryPrimitives.ReadUInt16BigEndian(data[4..]) <= sampleMax,
                    3 => length > 0 && length <= paletteEntries,
                    _ => false
                })) return false;
                transparency = data;
            }
            // Fixed-size non-inflating metadata only. Unknown chunks, ICC/text,
            // exif and every APNG chunk are intentionally outside this preview.
            else if (!((type.SequenceEqual("sRGB"u8) && length == 1 && data[0] <= 3) ||
                       (type.SequenceEqual("gAMA"u8) && length == 4) ||
                       (type.SequenceEqual("cHRM"u8) && length == 32) ||
                       (type.SequenceEqual("pHYs"u8) && length == 9 && data[8] <= 1)) ||
                     !fixedChunks.Add(BinaryPrimitives.ReadUInt32BigEndian(type))) return false;
        }
        return false;
    }

    private static bool WriteCanonicalPng(MemoryStream compressed, ReadOnlySpan<byte> header,
        ReadOnlySpan<byte> palette, ReadOnlySpan<byte> transparency, int rowBytes, int width, int height,
        int paletteEntries, int depth, int outputBudget, CancellationToken token, out ReadOnlyMemory<byte> canonical)
    {
        canonical = default;
        var frame = compressed.GetBuffer().AsSpan(0, checked((int)compressed.Length));
        // PNG requires DEFLATE, a window no larger than 32 KiB, and no preset dictionary.
        if (frame.Length < 8 || (frame[0] & 0x0f) != 8 || (frame[0] >> 4) > 7 ||
            (frame[1] & 0x20) != 0 || ((frame[0] << 8) | frame[1]) % 31 != 0) return false;
        var expectedAdler = BinaryPrimitives.ReadUInt32BigEndian(frame[^4..]);
        var chunkOffset = 8 + 12 + header.Length + (palette.IsEmpty ? 0 : 12 + palette.Length) +
            (transparency.IsEmpty ? 0 : 12 + transparency.Length);
        // Reserve four bytes for the IDAT CRC and twelve for IEND.
        const int footerBytes = 16;
        var dataOffset = chunkOffset + 8;
        if (outputBudget < dataOffset + 8 + footerBytes) return false;

        var output = new byte[outputBudget];
        BinaryPrimitives.WriteUInt64BigEndian(output, 0x89504E470D0A1A0AUL);
        var offset = 8 + WriteChunk(output.AsSpan(8), "IHDR"u8, header);
        if (!palette.IsEmpty) offset += WriteChunk(output.AsSpan(offset), "PLTE"u8, palette);
        if (!transparency.IsEmpty) WriteChunk(output.AsSpan(offset), "tRNS"u8, transparency);

        const uint modulus = 65521;
        uint a = 1, b = 0;
        compressed.Position = 0;
        var row = new byte[rowBytes + 1];
        var indexed = paletteEntries == 0 ? null : new byte[rowBytes];
        var prevIndexed = paletteEntries == 0 ? null : new byte[rowBytes];
        try
        {
            using var inflater = new ZLibStream(compressed, CompressionMode.Decompress, leaveOpen: true);
            // This MemoryStream is non-expandable. Output beyond the budget is refused
            // during the write/flush itself, before it can allocate a larger buffer.
            using var capped = new MemoryStream(output, 0, output.Length - footerBytes, writable: true);
            capped.SetLength(dataOffset);
            capped.Position = dataOffset;
            using (var encoder = new ZLibStream(capped, CompressionLevel.Fastest, leaveOpen: true))
            {
                for (var y = 0; y < height; y++)
                {
                    token.ThrowIfCancellationRequested();
                    inflater.ReadExactly(row);
                    if (row[0] > 4) return false;
                    if (indexed is not null && prevIndexed is not null)
                    {
                        if (!ValidatePaletteRow(row, indexed, prevIndexed, width, depth, paletteEntries)) return false;
                        (indexed, prevIndexed) = (prevIndexed, indexed);
                    }
                    foreach (var value in row)
                    {
                        a += value;
                        if (a >= modulus) a -= modulus;
                        b += a;
                        if (b >= modulus) b -= modulus;
                    }
                    encoder.Write(row);
                }

                // No more than one byte beyond the exact raw raster is read.
                // The decoder may read ahead, but its original framing is never forwarded.
                if (inflater.ReadByte() != -1 || ((b << 16) | a) != expectedAdler) return false;
            }
            token.ThrowIfCancellationRequested();
            var dataEnd = (int)capped.Position;
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(chunkOffset), (uint)(dataEnd - dataOffset));
            "IDAT"u8.CopyTo(output.AsSpan(chunkOffset + 4));
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(dataEnd), Crc(output.AsSpan(chunkOffset + 4,
                dataEnd - chunkOffset - 4)));
            var end = dataEnd + 4 + WriteChunk(output.AsSpan(dataEnd + 4), "IEND"u8, []);
            canonical = output.AsSpan(0, end).ToArray();
            return true;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool ValidatePaletteRow(ReadOnlySpan<byte> row, Span<byte> current, ReadOnlySpan<byte> previous,
        int width, int depth, int paletteEntries)
    {
        // Indexed color always filters with one byte per pixel group; reconstruct
        // to reject invalid palette indices, but re-encode the original filtered row.
        for (var i = 0; i < current.Length; i++)
        {
            int left = i == 0 ? 0 : current[i - 1], up = previous[i], upperLeft = i == 0 ? 0 : previous[i - 1];
            var predictor = row[0] switch
            {
                1 => left,
                2 => up,
                3 => (left + up) / 2,
                4 => Paeth(left, up, upperLeft),
                _ => 0
            };
            current[i] = unchecked((byte)(row[i + 1] + predictor));
        }
        var mask = (1 << depth) - 1;
        for (var x = 0; x < width; x++)
        {
            var bit = x * depth;
            if (((current[bit / 8] >> (8 - depth - (bit % 8))) & mask) >= paletteEntries) return false;
        }
        return true;

        static int Paeth(int left, int up, int upperLeft)
        {
            var sum = left + up - upperLeft;
            var dl = Math.Abs(sum - left);
            var du = Math.Abs(sum - up);
            var dul = Math.Abs(sum - upperLeft);
            return dl <= du && dl <= dul ? left : du <= dul ? up : upperLeft;
        }
    }

    private static int WriteChunk(Span<byte> destination, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        BinaryPrimitives.WriteUInt32BigEndian(destination, (uint)data.Length);
        type.CopyTo(destination[4..]);
        data.CopyTo(destination[8..]);
        BinaryPrimitives.WriteUInt32BigEndian(destination[(8 + data.Length)..], Crc(destination.Slice(4, 4 + data.Length)));
        return 12 + data.Length;
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var value = uint.MaxValue;
        foreach (var b in bytes)
        {
            value ^= b;
            for (var bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) != 0 ? 0xedb88320U : 0);
        }
        return ~value;
    }
}
