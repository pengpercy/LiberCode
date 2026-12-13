using System.Text;
using System.Text.RegularExpressions;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Composer;

/// <summary>Builds a T3-compatible, prompt-only URL locally. No navigation or network access.</summary>
public static partial class PromptShareLink
{
    private const string Target = "https://app.t3.codes/new?prompt=";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // Project only the editor text. Never expand a context record, read a file,
    // or include attachment, project, thread or model metadata in the URL.
    public static string? CreateForDraft(string? text)
    {
        if (text is null || text.Length is 0 or > PromptSharePreviewParser.MaximumPromptLength) return null;
        var visible = ComposerInlineTokens.FileLinksToPlainText(text);
        try
        {
            if (visible.Contains("t3-context:", StringComparison.OrdinalIgnoreCase))
                visible = DraftChip().Replace(visible, static match =>
                {
                    var label = match.Groups["label"].Value;
                    var image = match.Groups["image"].Success;
                    var kind = match.Groups["kind"].Value;
                    return image == (kind == "image") && !string.IsNullOrWhiteSpace(label) &&
                        !label.Contains(match.Groups["id"].Value, StringComparison.OrdinalIgnoreCase)
                        ? label : match.Value;
                });
        }
        catch (RegexMatchTimeoutException) { return null; }

        // Check after the normalizer too: stripping invisibles must not turn a
        // malformed marker into an internal identifier or inline image payload.
        var link = Create(visible);
        if (link is null || PromptSharePreviewParser.Parse(link).Preview is not { } preview) return null;
        var body = Uri.UnescapeDataString(preview.Body);
        if (body.Contains("t3-context:", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("data:image", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("file://", StringComparison.OrdinalIgnoreCase)) return null;
        // If a local mention could not be projected to its basename, fail closed.
        if (body.Contains('@') && ComposerInlineTokens.Collect(body + " ").Any(token =>
            token.Kind == ComposerInlineTokenKind.Mention && token.Value.AsSpan().IndexOfAny('/', '\\') >= 0)) return null;
        for (var i = body.IndexOf("](", StringComparison.Ordinal); i >= 0; i = body.IndexOf("](", i + 2, StringComparison.Ordinal))
        {
            var href = body.AsSpan(i + 2);
            if (!href.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !href.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return null;
        }
        return link;
    }

    [GeneratedRegex(@"(?<image>!)?\[(?<label>[^\[\]\\/%\r\n]{1,200})\]\(t3-context://v1/(?<kind>image|terminal|review-comment)/(?<id>[A-Za-z0-9_-]{1,128})\)",
        RegexOptions.CultureInvariant, 100)]
    private static partial Regex DraftChip();

    public static string? Create(string? prompt)
    {
        if (prompt is null || prompt.Length is 0 or > PromptSharePreviewParser.MaximumPromptLength) return null;
        try { _ = StrictUtf8.GetByteCount(prompt); }
        catch (EncoderFallbackException) { return null; }

        // Reuse the same normalization and hidden-character rules as the preview
        // on paste, so the URL never carries invisible extra instructions.
        var link = Target + Uri.EscapeDataString(prompt);
        var parsed = PromptSharePreviewParser.Parse(link);
        if (parsed.Preview is not { } preview) return null;
        return preview.Body == prompt ? link : Target + Uri.EscapeDataString(preview.Body);
    }
}
