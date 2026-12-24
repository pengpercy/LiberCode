using System.Text;
using System.Text.Json;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

/// <summary>Classifies only bounded, already-retained literal tool output for presentation.</summary>
internal static class WorkLogJsonClassifier
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 64 };
    // ECMAScript trim/\s (not .NET's broader char.IsWhiteSpace).
    private const string JsWhiteSpace = "\t\n\v\f\r \u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000\ufeff";

    internal static bool IsJsonToolText(string? source)
    {
        if (source is null || source.Length == 0 || source.Length > TimelineToolOutput.MaximumCharacters ||
            source.StartsWith(TimelineToolOutput.TruncationMarker, StringComparison.Ordinal)) return false;

        // Match the retained preview's line ceiling; never inspect discarded data.
        var lineBreaks = 0;
        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] is not ('\r' or '\n')) continue;
            if (source[i] == '\r' && i + 1 < source.Length && source[i + 1] == '\n') i++;
            if (++lineBreaks >= TimelineToolOutput.MaximumLines) return false;
        }

        try { _ = StrictUtf8.GetByteCount(source); }
        catch (EncoderFallbackException) { return false; }
        if (Parse(source)) return true;
        var trimmed = source.Trim(JsWhiteSpace.ToCharArray());
        return trimmed.Length > 0 &&
            (Documents(trimmed, blankLines: true) || Documents(trimmed, blankLines: false));
    }

    private static bool Documents(string text, bool blankLines)
    {
        // Blank-line mode matches /\n\s*\n/ (greedy); line mode matches /\n\s*/.
        // Every partition must parse; only the latter requires an object/array.
        var count = 0;
        var start = 0;
        for (var pos = 0; pos < text.Length;)
        {
            if (text[pos] != '\n') { pos++; continue; }
            var after = pos + 1;
            var lastNewline = pos;
            while (after < text.Length && JsWhiteSpace.Contains(text[after]))
            {
                if (text[after] == '\n') lastNewline = after;
                after++;
            }
            if (blankLines && lastNewline == pos) { pos = after; continue; }
            if (!Part(text.AsSpan(start, pos - start), !blankLines) || ++count >= TimelineToolOutput.MaximumLines)
                return false;
            start = blankLines ? lastNewline + 1 : after;
            pos = after;
        }
        if (blankLines && count == 0) return false;
        return Part(text.AsSpan(start), !blankLines);

        static bool Part(ReadOnlySpan<char> part, bool requireContainer) =>
            !part.IsEmpty && (!requireContainer || part[0] is '[' or '{') && Parse(part.ToString());
    }

    private static bool Parse(string value)
    {
        try
        {
            // Structural parse only: no JSON member, value, URI or MIME type is ever
            // interpreted, materialized as UI, reserialized, resolved or executed.
            using var document = JsonDocument.Parse(StrictUtf8.GetBytes(value), Options);
            return true;
        }
        catch (JsonException) { return false; }
        catch (EncoderFallbackException) { return false; }
    }
}
