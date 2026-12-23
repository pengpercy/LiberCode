namespace LiberCode.Core.Preview;

/// <summary>Admission only for bytes already read and CRC-checked from a selected ordinary ZIP member.
/// Never interprets a member label as a host path or exposes extracted files.</summary>
public static class ArchiveMemberPngPreview
{
    public const int MaximumPixels = 4 * 1024 * 1024;
    public const int MaximumBytes = 512 * 1024;
    public const int MaximumOutputDimension = 1024;
    public static bool IsPngMember(LocalArchiveEntry entry) =>
        !entry.Directory && entry.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase);

    public static bool TryPrepare(LocalArchiveEntry entry, ReadOnlySpan<byte> bytes,
        CancellationToken token, out ReadOnlyMemory<byte> canonical)
    {
        canonical = default;
        token.ThrowIfCancellationRequested();
        if (!IsPngMember(entry) || entry.Size is <= 0 or > MaximumBytes || bytes.Length != entry.Size ||
            LocalMediaPreviewPolicy.Inspect(bytes, "image/png").Error != LocalMediaPreviewError.None ||
            RasterHeaderDimensions.Read(bytes) is not { } dimensions ||
            !RasterHeaderDimensions.FitsPixelBudget(dimensions, MaximumPixels) ||
            (ulong)dimensions.Height > (ulong)dimensions.Width * MaximumOutputDimension) return false;
        // The shared width-based decoder clamps a scaled width under one to
        // one pixel. Extremely tall images would then exceed the height cap;
        // leave them in source/fallback mode before any native decode.
        // Reuse the existing narrow ordinary PNG parser. It verifies chunk
        // CRCs and exact bounded inflate, discards unsupported metadata, and
        // emits a canonical in-memory PNG. Validated sBIT is supported for
        // the native Skia encoder, as in the saved notebook preview.
        return DocxEmbeddedPngs.TrySanitize(bytes, MaximumPixels, MaximumBytes, token,
            out canonical, out _, out _, allowSignificantBits: true);
    }
}
