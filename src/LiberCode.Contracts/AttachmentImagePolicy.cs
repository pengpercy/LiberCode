namespace LiberCode.Contracts;

/// <summary>Separates model input from local preview metadata. A filename never grants provider image input.</summary>
public static class AttachmentImagePolicy
{
    // Only canonical values the existing composer emits after its byte/codec check.
    public static bool IsProviderRaster(string? mimeType) =>
        mimeType is "image/png" or "image/jpeg" or "image/gif" or "image/webp";

    public static bool HasSvgExtension(string name) => name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);

    public static bool IsSvgPreviewHint(string name, string? mimeType)
    {
        var mime = mimeType.AsSpan();
        if (mime.IndexOf(';') is var separator && separator >= 0) mime = mime[..separator];
        mime = mime.Trim();
        if (mime.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase)) return true;
        if (!HasSvgExtension(name)) return false;
        return mime.IsEmpty || mime.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase) ||
            mime.Equals("binary/octet-stream", StringComparison.OrdinalIgnoreCase) ||
            mime.Equals("application/unknown", StringComparison.OrdinalIgnoreCase) ||
            mime.Equals("video/mp2t", StringComparison.OrdinalIgnoreCase) ||
            mime.Equals("video/vnd.dlna.mpeg-tts", StringComparison.OrdinalIgnoreCase);
    }
}
