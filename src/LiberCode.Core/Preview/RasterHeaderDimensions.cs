using System.Buffers.Binary;

namespace LiberCode.Core.Preview;

public readonly record struct RasterDimensions(uint Width, uint Height);

/// <summary>Metadata only. A header match does not establish file type, integrity or decode permission.</summary>
public static class RasterHeaderDimensions
{
    public const int MaximumHeaderBytes = 256 * 1024;

    public static RasterDimensions? Read(ReadOnlySpan<byte> input)
    {
        var bytes = input[..Math.Min(input.Length, MaximumHeaderBytes)];
        var dimensions = Png(bytes, out _) ?? Gif(bytes) ?? WebP(bytes) ?? Jpeg(bytes, out _);
        return dimensions is { Width: > 0, Height: > 0 } ? dimensions : null;
    }

    // Unknown dimensions stay advisory for the caller's existing codec check.
    // An invalid signed budget must not become a large unsigned allowance.
    public static bool FitsPixelBudget(RasterDimensions? dimensions, int pixels) =>
        pixels > 0 && (dimensions is not { } known ||
            (known.Width > 0 && known.Height > 0 && (ulong)known.Width * known.Height <= (uint)pixels));

    /// <summary>Returns an explicitly declared TIFF orientation, or 1 for absent/unsupported data.</summary>
    public static ushort ReadExifOrientation(ReadOnlySpan<byte> input)
    {
        var bytes = input[..Math.Min(input.Length, MaximumHeaderBytes)];
        if (Png(bytes, out var png) is not null) return png;
        _ = Jpeg(bytes, out var jpeg);
        return jpeg;
    }

    private static RasterDimensions? Png(ReadOnlySpan<byte> bytes, out ushort orientation)
    {
        orientation = 1;
        if (bytes.Length < 24 || BinaryPrimitives.ReadUInt64BigEndian(bytes) != 0x89504E470D0A1A0AUL ||
            !bytes[12..16].SequenceEqual("IHDR"u8)) return null;
        var size = new RasterDimensions(Big32(bytes[16..]), Big32(bytes[20..]));
        for (var offset = 8; offset <= bytes.Length - 12;)
        {
            var length = Big32(bytes[offset..]);
            var chunk = bytes[(offset + 4)..(offset + 8)];
            if (length > (uint)(bytes.Length - offset - 12) || chunk.SequenceEqual("IDAT"u8)) break;
            if (chunk.SequenceEqual("eXIf"u8))
            {
                orientation = TiffOrientation(bytes.Slice(offset + 8, (int)length));
                return orientation >= 5 ? Swap(size) : size;
            }
            offset += 12 + (int)length;
        }
        return size;
    }

    private static RasterDimensions? Gif(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 10 && (bytes.StartsWith("GIF89a"u8) || bytes.StartsWith("GIF87a"u8))
            ? new(Little16(bytes[6..]), Little16(bytes[8..])) : null;

    private static RasterDimensions? WebP(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 20 || !bytes.StartsWith("RIFF"u8) || !bytes[8..12].SequenceEqual("WEBP"u8))
            return null;
        var chunk = bytes[12..16];
        if (bytes.Length >= 30 && chunk.SequenceEqual("VP8 "u8) &&
            bytes[23] == 0x9d && bytes[24] == 0x01 && bytes[25] == 0x2a)
            return new((uint)(Little16(bytes[26..]) & 0x3fff), (uint)(Little16(bytes[28..]) & 0x3fff));
        if (bytes.Length >= 25 && chunk.SequenceEqual("VP8L"u8) && bytes[20] == 0x2f)
        {
            var packed = BinaryPrimitives.ReadUInt32LittleEndian(bytes[21..]);
            return new((packed & 0x3fff) + 1, ((packed >> 14) & 0x3fff) + 1);
        }
        if (bytes.Length >= 30 && chunk.SequenceEqual("VP8X"u8))
            return new(Little24(bytes[24..]) + 1, Little24(bytes[27..]) + 1);
        return null;
    }

    private static RasterDimensions? Jpeg(ReadOnlySpan<byte> bytes, out ushort orientation)
    {
        orientation = 1;
        if (bytes.Length < 4 || bytes[0] != 0xff || bytes[1] != 0xd8) return null;
        RasterDimensions? frame = null;
        for (var offset = 2; offset <= bytes.Length - 2;)
        {
            if (bytes[offset++] != 0xff) break;
            var marker = bytes[offset];
            if (marker == 0xff) continue; // Fill byte.
            offset++;
            if (marker is 0xd9 or 0xda) break; // Never scan compressed image data.
            if (marker is 0x01 or >= 0xd0 and <= 0xd7) continue;
            if (offset > bytes.Length - 2) break;
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
            if (length < 2) break;
            var available = Math.Min(length, bytes.Length - offset);
            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc) && available >= 7)
                frame ??= new(BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 5)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 3)..]));
            if (marker == 0xe1 && orientation < 5 && length == available && available >= 8 &&
                bytes.Slice(offset + 2, 6).SequenceEqual("Exif\0\0"u8))
            {
                var candidate = TiffOrientation(bytes.Slice(offset + 8, available - 8));
                if (candidate > 1) orientation = candidate;
            }
            if (frame is { } size && orientation >= 5) return Swap(size);
            if (available < length) break;
            offset += length;
        }
        return frame;
    }

    private static ushort TiffOrientation(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8) return 1;
        var little = tiff.StartsWith("II"u8);
        if (!little && !tiff.StartsWith("MM"u8) || Endian16(tiff[2..], little) != 42) return 1;
        var offset = little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..]) : Big32(tiff[4..]);
        if (offset < 8 || offset > (uint)(tiff.Length - 2)) return 1;
        var directory = tiff[(int)offset..];
        var count = Endian16(directory, little);
        for (var i = 0; i < count && i < (directory.Length - 2) / 12; i++)
        {
            var entry = directory[(2 + i * 12)..];
            if (Endian16(entry, little) != 0x0112) continue;
            return Endian16(entry[2..], little) == 3 &&
                (little ? BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]) : Big32(entry[4..])) == 1 &&
                Endian16(entry[8..], little) is >= 1 and <= 8 and var orientation
                ? orientation : (ushort)1;
        }
        return 1;
    }

    private static RasterDimensions Swap(RasterDimensions size) => new(size.Height, size.Width);
    private static uint Big32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);
    private static ushort Little16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    private static uint Little24(ReadOnlySpan<byte> bytes) => (uint)(bytes[0] | (bytes[1] << 8) | (bytes[2] << 16));
    private static ushort Endian16(ReadOnlySpan<byte> bytes, bool little) => little
        ? Little16(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);
}
