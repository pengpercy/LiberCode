using System.Globalization;
using System.Text;

namespace LiberCode.Core.Composer;

public enum PromptSharePreviewError { None, UnsupportedLink, MalformedLink, MissingPrompt, TooLong, HiddenOnly }

public sealed record PromptSharePreview(string Title, string Body, int RemovedHiddenCharacters);
public sealed record PromptSharePreviewResult(PromptSharePreview? Preview, PromptSharePreviewError Error);

/// <summary>Parses pasted T3 new-prompt links into inert display text. It does not open or apply the link.</summary>
public static class PromptSharePreviewParser
{
    public const int MaximumPromptLength = 8_000;
    public const int MaximumLinkLength = 96_000;
    public const int MaximumTitleLength = 120;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static PromptSharePreviewResult Parse(string? input) => Parse(input, preserveTrailingSpaces: false);

    public static PromptSharePreviewResult ParseForNewThreadDraft(string? input) => Parse(input, preserveTrailingSpaces: true);

    private static PromptSharePreviewResult Parse(string? input, bool preserveTrailingSpaces)
    {
        if (input is null) return Error(PromptSharePreviewError.UnsupportedLink);
        if (input.Length > MaximumLinkLength) return Error(PromptSharePreviewError.TooLong);
        var pasted = input.Trim();
        try { _ = StrictUtf8.GetByteCount(pasted); }
        catch (EncoderFallbackException) { return Error(PromptSharePreviewError.MalformedLink); }
        var separator = pasted.IndexOfAny(['?', '#']);
        var target = separator < 0 ? pasted : pasted[..separator];
        if (target.Length > 256 || !IsSupportedTarget(target))
            return Error(PromptSharePreviewError.UnsupportedLink);
        if (separator < 0 || pasted[separator] != '?')
            return Error(PromptSharePreviewError.MissingPrompt);

        var fragment = pasted.IndexOf('#', separator + 1);
        var query = pasted.AsSpan(separator + 1, (fragment < 0 ? pasted.Length : fragment) - separator - 1);
        string? prompt = null;
        foreach (var field in query.Split('&'))
        {
            var pair = query[field];
            var equal = pair.IndexOf('=');
            if (!TryDecode(pair[..(equal < 0 ? pair.Length : equal)], out var name))
                return Error(PromptSharePreviewError.MalformedLink);
            if (name != "prompt") continue; // Routing and other metadata are never applied.
            if (prompt is not null || !TryDecode(equal < 0 ? [] : pair[(equal + 1)..], out prompt))
                return Error(PromptSharePreviewError.MalformedLink);
        }

        if (prompt is null) return Error(PromptSharePreviewError.MissingPrompt);
        if (prompt.Length > MaximumPromptLength) return Error(PromptSharePreviewError.TooLong);

        var normalized = prompt.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')
            .Replace('\u2028', '\n').Replace('\u2029', '\n');
        var visible = new StringBuilder(normalized.Length);
        var removed = 0;
        foreach (var rune in normalized.EnumerateRunes())
        {
            if (IsHidden(rune)) removed++;
            else visible.Append(rune.ToString());
        }
        var body = TrimVisiblePrompt(visible.ToString(), preserveTrailingSpaces);
        if (body.Length == 0)
            return Error(removed == 0 ? PromptSharePreviewError.MissingPrompt : PromptSharePreviewError.HiddenOnly);
        var line = body.AsSpan(0, body.IndexOf('\n') is var newline && newline >= 0 ? newline : body.Length).Trim();
        // The display title may abbreviate, but only at a whole text-element
        // boundary. A single enormous cluster cannot become a partial glyph.
        var length = 0;
        while (length < line.Length)
        {
            var element = StringInfo.GetNextTextElementLength(line[length..]);
            if (element > MaximumTitleLength - length) break;
            length += element;
        }
        if (length == 0) return Error(PromptSharePreviewError.TooLong);
        return new(new(line[..length].ToString(), body, removed), PromptSharePreviewError.None);
    }

    // Discard leading blank lines, not indentation on the first visible
    // line of a multiline prompt. As in T3, inline and slash prompts trim edges.
    private static string TrimVisiblePrompt(string text, bool preserveTrailingSpaces)
    {
        var start = 0;
        for (var index = 0; index < text.Length && char.IsWhiteSpace(text[index]); index++)
            if (text[index] == '\n') start = index + 1;

        var remaining = text.AsSpan(start);
        var trimmed = remaining.TrimEnd();
        // Preserve an explicit ASCII space suffix only on the last visible line.
        if (preserveTrailingSpaces && !trimmed.IsEmpty && remaining[trimmed.Length..].IndexOfAnyExcept(' ') < 0)
            trimmed = remaining;
        var unindented = trimmed.TrimStart();
        if (!trimmed.Contains('\n') || StartsWithSlashCommand(unindented))
            return unindented.ToString();
        return trimmed.ToString();
    }

    private static bool StartsWithSlashCommand(ReadOnlySpan<char> text)
    {
        if (text.Length < 2 || text[0] != '/' || text[1] == '/' || char.IsWhiteSpace(text[1])) return false;
        for (var index = 2; index < text.Length && !char.IsWhiteSpace(text[index]); index++)
            if (text[index] == '/') return false;
        return true;
    }

    private static bool IsSupportedTarget(string target)
    {
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 || !uri.IsDefaultPort)
            return false;
        return uri.Scheme switch
        {
            "https" => uri.Host == "app.t3.codes" && uri.AbsolutePath is "/new" or "/new/",
            "t3code" => uri.Host == "new" && uri.AbsolutePath is "" or "/",
            _ => false
        };
    }

    private static bool IsHidden(Rune rune)
    {
        if (rune.Value is '\n' or '\t') return false;
        return Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format ||
            rune.Value is 0x034F or 0x115F or 0x1160 or >= 0x17B4 and <= 0x17B5 or >= 0x180B and <= 0x180F or
            0x3164 or >= 0xFE00 and <= 0xFE0D or 0xFFA0 or >= 0xFFF0 and <= 0xFFFB or >= 0xE0000 and <= 0xE0FFF;
    }

    private static bool TryDecode(ReadOnlySpan<char> raw, out string decoded)
    {
        decoded = "";
        try
        {
            var result = new StringBuilder(raw.Length);
            for (var index = 0; index < raw.Length;)
            {
                if (raw[index] != '%')
                {
                    result.Append(raw[index] == '+' ? ' ' : raw[index]);
                    index++;
                    continue;
                }
                // Decode each consecutive percent-byte run as strict UTF-8.
                // The URL bound above also bounds allocations on malformed input.
                var start = index;
                do
                {
                    if (index > raw.Length - 3 || !Uri.IsHexDigit(raw[index + 1]) || !Uri.IsHexDigit(raw[index + 2]))
                        return false;
                    index += 3;
                } while (index < raw.Length && raw[index] == '%');

                var bytes = new byte[(index - start) / 3];
                for (var i = 0; i < bytes.Length; i++)
                    bytes[i] = (byte)(Uri.FromHex(raw[start + i * 3 + 1]) * 16 + Uri.FromHex(raw[start + i * 3 + 2]));
                result.Append(StrictUtf8.GetString(bytes));
            }
            decoded = result.ToString();
            _ = StrictUtf8.GetByteCount(decoded); // Reject raw invalid UTF-16 too.
            return true;
        }
        catch (DecoderFallbackException) { return false; }
        catch (EncoderFallbackException) { return false; }
    }

    private static PromptSharePreviewResult Error(PromptSharePreviewError error) => new(null, error);
}
