namespace LiberCode.Core.Preview;

/// <summary>A strictly bounded literal PNG for passive chat presentation only.
/// Never interprets a URI, opens a path or returns an original encoded frame.</summary>
public static class ChatLiteralDataPng
{
    public const string Prefix = "data:image/png;base64,";
    public const int MaximumSource = 32 * 1024, MaximumEncoded = 16 * 1024;
    public const int MaximumDimension = 512, MaximumCanonicalBytes = 32 * 1024;

    public static DocxEmbeddedPngPreview? Prepare(string literal, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!literal.StartsWith(Prefix, StringComparison.Ordinal) ||
            literal.Length > Prefix.Length + MaximumEncoded) return null;
        var encoded = literal.AsSpan(Prefix.Length);
        if (encoded.Length == 0 || encoded.Length % 4 != 0) return null;
        foreach (var ch in encoded)
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('+' or '/' or '=')) return null;
        var data = new byte[encoded.Length / 4 * 3];
        if (!Convert.TryFromBase64Chars(encoded, data, out var length) ||
            !encoded.SequenceEqual(Convert.ToBase64String(data, 0, length).AsSpan()) ||
            RasterHeaderDimensions.Read(data.AsSpan(0, length)) is not
                { Width: > 0 and <= MaximumDimension, Height: > 0 and <= MaximumDimension }) return null;
        return DocxEmbeddedPngs.TrySanitize(data.AsSpan(0, length), MaximumDimension * MaximumDimension,
            MaximumCanonicalBytes, token, out var canonical, out var width, out var height, allowSignificantBits: true)
            ? new(canonical, width, height) : null;
    }
}
