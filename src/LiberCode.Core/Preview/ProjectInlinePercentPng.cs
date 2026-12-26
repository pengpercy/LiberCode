namespace LiberCode.Core.Preview;

/// <summary>A bounded inert literal project-icon data candidate. No URI, path or network interpretation.</summary>
public static class ProjectInlinePercentPng
{
    public const string Prefix = "data:image/png,";
    public const int MaximumUrlLength = 8192;
    private const int MaximumDimension = 512, MaximumCanonicalBytes = 32 * 1024;

    public static bool TryPrepare(string declaration, out ReadOnlyMemory<byte> canonical)
    {
        canonical = default;
        if (declaration.Length > MaximumUrlLength ||
            !declaration.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var payload = declaration.AsSpan(Prefix.Length);
        if (payload.Length == 0 || payload.Length % 3 != 0) return false;

        // This is an exact percent-byte spelling, not percent-decoded text.
        // Refuse mixed/unescaped characters, aliases, delimiters and malformed
        // triplets instead of using any URI parser or filesystem route.
        var bytes = new byte[payload.Length / 3];
        for (var index = 0; index < bytes.Length; index++)
        {
            var at = index * 3;
            var high = Hex(payload[at + 1]);
            var low = Hex(payload[at + 2]);
            if (payload[at] != '%' || high < 0 || low < 0) return false;
            bytes[index] = (byte)((high << 4) | low);
        }

        if (RasterHeaderDimensions.Read(bytes) is not { Width: > 0 and <= MaximumDimension, Height: > 0 and <= MaximumDimension })
            return false;
        // Reuse the CRC/inflate/ordinary PNG admission path used by passive
        // local previews, with the project icon's stricter dimensions and
        // a bounded canonical in-memory PNG. Never retain the URL.
        return DocxEmbeddedPngs.TrySanitize(bytes, MaximumDimension * MaximumDimension,
            MaximumCanonicalBytes, CancellationToken.None, out canonical, out _, out _, allowSignificantBits: true);
    }

    private static int Hex(char value) => value switch
    {
        >= '0' and <= '9' => value - '0',
        >= 'a' and <= 'f' => value - 'a' + 10,
        >= 'A' and <= 'F' => value - 'A' + 10,
        _ => -1
    };
}
