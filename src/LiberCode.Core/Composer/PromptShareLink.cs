using System.Text;

namespace LiberCode.Core.Composer;

/// <summary>Builds a T3-compatible, prompt-only URL locally. No navigation or network access.</summary>
public static class PromptShareLink
{
    private const string Target = "https://app.t3.codes/new?prompt=";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static string? Create(string? prompt)
    {
        if (prompt is null) return null;
        var text = prompt.Trim();
        if (text.Length is 0 or > PromptSharePreviewParser.MaximumPromptLength) return null;
        try { _ = StrictUtf8.GetByteCount(text); }
        catch (EncoderFallbackException) { return null; }

        // Reuse the same normalization and hidden-character rules as the preview
        // on paste, so the URL never carries invisible extra instructions.
        var link = Target + Uri.EscapeDataString(text);
        var parsed = PromptSharePreviewParser.Parse(link);
        if (parsed.Preview is not { } preview) return null;
        return preview.Body == text ? link : Target + Uri.EscapeDataString(preview.Body);
    }
}
