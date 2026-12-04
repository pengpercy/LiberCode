using System.Buffers.Binary;

namespace LiberCode.Core.Preview;

public enum LocalMediaPreviewError
{
    None,
    Empty,
    TooLarge,
    UnsupportedType,
    TypeMismatch,
    Missing,
    Unreadable,
    Disallowed,
    AccessDenied
}

public readonly record struct LocalMediaPreviewResult(string? MediaType, LocalMediaPreviewError Error);

/// <summary>
/// Preflights the type and byte count of a complete snapshot obtained by a caller
/// from an explicitly selected local source. Never opens files/URLs or decodes.
/// Acceptance is not proof of file integrity or permission to render or share.
/// </summary>
public static class LocalMediaPreviewPolicy
{
    public const int MaxBytes = 10 * 1024 * 1024;

    public static LocalMediaPreviewResult Inspect(ReadOnlySpan<byte> snapshot, string? declaredMediaType = null)
    {
        if (snapshot.IsEmpty) return Reject(LocalMediaPreviewError.Empty);
        if (snapshot.Length > MaxBytes) return Reject(LocalMediaPreviewError.TooLarge);
        var mediaType = Identify(snapshot);
        if (mediaType is null) return Reject(LocalMediaPreviewError.UnsupportedType);
        if (declaredMediaType is not null && !string.Equals(declaredMediaType, mediaType, StringComparison.OrdinalIgnoreCase))
            return Reject(LocalMediaPreviewError.TypeMismatch);
        return new(mediaType, LocalMediaPreviewError.None);
    }

    private static string? Identify(ReadOnlySpan<byte> value)
    {
        // Require minimal container structure in addition to the magic bytes.
        // This is not a decoder or a complete integrity check.
        if (value.Length >= 33 && BinaryPrimitives.ReadUInt64BigEndian(value) == 0x89504e470d0a1a0aUL &&
            value[8..16].SequenceEqual("\0\0\0\rIHDR"u8))
            return "image/png";
        // Standalone JPEG starts with SOI followed by a marker segment.
        if (value.Length >= 10 && value[0] == 0xff && value[1] == 0xd8 && value[2] == 0xff &&
            (value[3] is >= 0xe0 and <= 0xef or 0xdb or 0xc0 or 0xc1 or 0xc2 or 0xc4 or 0xfe) &&
            BinaryPrimitives.ReadUInt16BigEndian(value[4..6]) is >= 2 and var segmentLength &&
            segmentLength <= value.Length - 4 && value[^2] == 0xff && value[^1] == 0xd9)
            return "image/jpeg";
        if (value.Length >= 14 && (value.StartsWith("GIF87a"u8) || value.StartsWith("GIF89a"u8)) && value[^1] == 0x3b)
            return "image/gif";
        if (value.Length >= 20 && value.StartsWith("RIFF"u8) && value[8..12].SequenceEqual("WEBP"u8) &&
            BinaryPrimitives.ReadUInt32LittleEndian(value[4..8]) == (uint)(value.Length - 8) &&
            (value[12..16].SequenceEqual("VP8 "u8) || value[12..16].SequenceEqual("VP8L"u8) || value[12..16].SequenceEqual("VP8X"u8)) &&
            BinaryPrimitives.ReadUInt32LittleEndian(value[16..20]) is > 0 and var chunkLength && chunkLength <= (uint)(value.Length - 20))
            return "image/webp";
        return null;
    }

    private static LocalMediaPreviewResult Reject(LocalMediaPreviewError error) => new(null, error);
}
