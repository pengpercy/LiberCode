using System.Buffers.Binary;
using LiberCode.Core.Preview;
using SkiaSharp;

namespace LiberCode.ViewModels;

/// <summary>
/// Bounded static PNG preparation for newly selected files only. The original
/// private snapshot is never rewritten, and the caller owns the derived copy.
/// </summary>
internal static class SelectedPngCompression
{
    // Full native decode, not just thumbnail geometry. This is intentionally
    // narrower than the existing 64M-pixel preview envelope.
    private const int MaxPixels = 16_000_000;
    private const int MaxEdge = 4096;
    private const int MaxChunks = 65_536;
    private static readonly uint[] CrcTable = CreateCrcTable();
    private static readonly int[] Qualities = [92, 85, 78, 68];

    public static byte[]? TryEncode(string privatePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var source = File.OpenRead(privatePath);
        if (source.Length is <= ComposerAttachment.MaxImageBytes or > ComposerAttachment.MaxFileBytes)
            return null;
        Span<byte> header = stackalloc byte[24];
        source.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt64BigEndian(header) != 0x89504E470D0A1A0AUL)
            throw new InvalidDataException("image-type");
        if (RasterHeaderDimensions.Read(header) is not { } dimensions ||
            !RasterHeaderDimensions.FitsPixelBudget(dimensions, MaxPixels) ||
            dimensions.Width > MaxEdge || dimensions.Height > MaxEdge)
            return null;
        source.Position = 0;
        if (!IsStaticPng(source, token)) return null;
        source.Position = 0;
        using var wrapped = new SKManagedStream(source, false);
        using var codec = SKCodec.Create(wrapped);
        // SkiaSharp's installed API documents zero for a single-frame
        // image; other codec implementations may report one. The strict PNG
        // chunk gate still excludes animation independently of this count.
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png ||
            codec.EncodedOrigin != SKEncodedOrigin.TopLeft || codec.FrameCount is < 0 or > 1 ||
            codec.Info.Width != dimensions.Width || codec.Info.Height != dimensions.Height)
            return null;
        token.ThrowIfCancellationRequested();
        using var colorSpace = SKColorSpace.CreateSrgb();
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888,
            codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul, colorSpace);
        using var bitmap = new SKBitmap(info);
        if (bitmap.GetPixels() == IntPtr.Zero || codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
            return null;
        foreach (var quality in Qualities)
        {
            token.ThrowIfCancellationRequested();
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Webp, quality);
            token.ThrowIfCancellationRequested();
            if (encoded is null || encoded.Size == 0 || encoded.Size > ComposerAttachment.MaxImageBytes)
                continue;
            var bytes = encoded.ToArray();
            using var checkStream = new MemoryStream(bytes, writable: false);
            using var checkWrapped = new SKManagedStream(checkStream, false);
            using var check = SKCodec.Create(checkWrapped);
            if (check is null || check.EncodedFormat != SKEncodedImageFormat.Webp ||
                check.Info.Width != info.Width || check.Info.Height != info.Height || check.FrameCount is < 0 or > 1 ||
                check.EncodedOrigin != SKEncodedOrigin.TopLeft)
                return null;
            return bytes;
        }
        // No forced downscaling, JPEG matte or animation flattening.
        return null;
    }

    private static bool IsStaticPng(Stream source, CancellationToken token)
    {
        Span<byte> signature = stackalloc byte[8];
        source.ReadExactly(signature);
        if (BinaryPrimitives.ReadUInt64BigEndian(signature) != 0x89504E470D0A1A0AUL) return false;
        Span<byte> chunkHeader = stackalloc byte[8];
        Span<byte> checksum = stackalloc byte[4];
        var buffer = new byte[65_536];
        var sawIdat = false;
        var singletonTypes = new HashSet<uint>();
        for (var chunk = 0; chunk < MaxChunks && source.Length - source.Position >= 12; chunk++)
        {
            token.ThrowIfCancellationRequested();
            source.ReadExactly(chunkHeader);
            var length = BinaryPrimitives.ReadUInt32BigEndian(chunkHeader);
            var type = chunkHeader[4..];
            if (length > source.Length - source.Position - 4 || !AllowedChunk(type, length))
                return false;
            if (chunk == 0 ? !type.SequenceEqual("IHDR"u8) || length != 13 : type.SequenceEqual("IHDR"u8))
                return false;
            if (type.SequenceEqual("IDAT"u8)) sawIdat = true;
            else if (!singletonTypes.Add(BinaryPrimitives.ReadUInt32BigEndian(type)) ||
                sawIdat && !type.SequenceEqual("IEND"u8))
                return false;
            var crc = ExtendCrc(uint.MaxValue, type);
            for (var remaining = length; remaining > 0;)
            {
                token.ThrowIfCancellationRequested();
                var count = (int)Math.Min((uint)buffer.Length, remaining);
                source.ReadExactly(buffer.AsSpan(0, count));
                crc = ExtendCrc(crc, buffer.AsSpan(0, count));
                remaining -= (uint)count;
            }
            source.ReadExactly(checksum);
            if (~crc != BinaryPrimitives.ReadUInt32BigEndian(checksum)) return false;
            if (type.SequenceEqual("IEND"u8))
                return length == 0 && sawIdat && source.Position == source.Length;
        }
        return false;
    }

    // Only bounded, uncompressed metadata understood by this decoder slice.
    // Refuse animation, Exif/ICC profiles, embedded text and unknown chunks
    // rather than invoking a native metadata decompressor on arbitrary data.
    private static bool AllowedChunk(ReadOnlySpan<byte> type, uint length) =>
        type.SequenceEqual("IHDR"u8) && length == 13 ||
        type.SequenceEqual("PLTE"u8) && length is >= 3 and <= 768 && length % 3 == 0 ||
        type.SequenceEqual("tRNS"u8) && length is >= 1 and <= 256 ||
        type.SequenceEqual("gAMA"u8) && length == 4 ||
        type.SequenceEqual("cHRM"u8) && length == 32 ||
        type.SequenceEqual("sRGB"u8) && length == 1 ||
        type.SequenceEqual("pHYs"u8) && length == 9 ||
        type.SequenceEqual("sBIT"u8) && length is >= 1 and <= 4 ||
        type.SequenceEqual("IDAT"u8) ||
        type.SequenceEqual("IEND"u8) && length == 0;

    private static uint ExtendCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes) crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
        return crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (var i = 0; i < table.Length; i++)
        {
            var value = (uint)i;
            for (var bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) != 0 ? 0xedb88320U : 0U);
            table[i] = value;
        }
        return table;
    }
}
