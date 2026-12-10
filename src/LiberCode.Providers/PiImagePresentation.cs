namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    // Called only after the existing attachment admission. Prefer a recognized
    // signature for wire metadata without opening, decoding, or altering bytes.
    internal static string PiImagePresentation(ReadOnlySpan<byte> bytes, string declaredMimeType)
    {
        var mimeType = declaredMimeType;
        if (bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }))
            mimeType = "image/png";
        else if (bytes.StartsWith(new byte[] { 0xff, 0xd8, 0xff }))
            mimeType = "image/jpeg";
        else if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
            mimeType = "image/gif";
        else if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8))
            mimeType = "image/webp";

        return "{\"type\":\"image\",\"mimeType\":" + Quote(mimeType) +
            ",\"data\":" + Quote(Convert.ToBase64String(bytes)) + "}";
    }
}
