using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Orchestration;

/// <summary>Clipboard provenance only. A record cannot grant context, resolve paths or authorize actions.</summary>
public static partial class ComposerContextClipboard
{
    private const int MaximumFragment = 512_000;
    private const int MaximumRecords = 100;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    public sealed record Fragment(string Json, string? SingleLiteral);

    public static Fragment? Decode(string? raw)
    {
        if (raw is null || raw.Length is 0 or > MaximumFragment) return null;
        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (Number(root, "version") != 1 || Property(root, "source") is not { ValueKind: JsonValueKind.Object } source ||
                Text(source, "environmentId", 255, nonempty: true) is not { } environment ||
                Property(root, "records") is not { ValueKind: JsonValueKind.Array } records ||
                records.GetArrayLength() > MaximumRecords) return null;
            var thread = Text(source, "threadId", 255, nonempty: true);
            var message = Text(source, "messageId", 255, nonempty: true);
            if (Property(source, "threadId").ValueKind != JsonValueKind.Undefined && thread is null ||
                Property(source, "messageId").ValueKind != JsonValueKind.Undefined && message is null) return null;

            using var buffer = new MemoryStream();
            using var output = new Utf8JsonWriter(buffer);
            output.WriteStartObject();
            output.WriteNumber("version", 1);
            output.WriteStartObject("source");
            output.WriteString("environmentId", environment);
            if (thread is not null) output.WriteString("threadId", thread);
            if (message is not null) output.WriteString("messageId", message);
            output.WriteEndObject();
            output.WriteStartArray("records");
            var count = 0;
            string? single = null;
            foreach (var record in records.EnumerateArray())
            {
                if (Number(record, "version") != 1 || Text(record, "contextId", 128, nonempty: true) is not { } id ||
                    !id.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-') ||
                    Text(record, "label", 200) is not { } label) continue;
                switch (Text(record, "kind", 40))
                {
                    case "terminal" when Text(record, "terminalId", 255, nonempty: true) is { } terminal &&
                        Text(record, "terminalLabel", 255, nonempty: true) is { } terminalLabel &&
                        Number(record, "lineStart") is { } from && Number(record, "lineEnd") is { } to && from >= 0 &&
                        to >= from && Text(record, "text", 64_000) is { } text:
                        Begin("terminal");
                        output.WriteString("terminalId", terminal);
                        output.WriteString("terminalLabel", terminalLabel);
                        output.WriteNumber("lineStart", from);
                        output.WriteNumber("lineEnd", to);
                        output.WriteString("text", text);
                        output.WriteEndObject();
                        single = text;
                        break;
                    case "skill" when Text(record, "name", 255, nonempty: true) is { } name &&
                        name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or ':'):
                        Begin("skill");
                        output.WriteString("name", name);
                        output.WriteEndObject();
                        single = "$" + name;
                        break;
                    default: continue;
                }
                count++;

                void Begin(string kind)
                {
                    output.WriteStartObject();
                    output.WriteNumber("version", 1);
                    output.WriteString("contextId", id);
                    output.WriteString("kind", kind);
                    output.WriteString("label", label);
                }
            }
            output.WriteEndArray();
            output.WriteEndObject();
            output.Flush();
            // Do not replace or hide mismatched clipboard text. Unknown records never become side effects.
            return buffer.Length <= MaximumFragment
                ? new(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length), count == 1 ? single : null)
                : null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    public static string EncodeHtml(string text, Fragment fragment) =>
        "<pre data-t3-context-fragment=\"" + Uri.EscapeDataString(fragment.Json) + "\">" +
        text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal) + "</pre>";

    public static Fragment? DecodeHtml(string? html)
    {
        if (html is null || html.Length is 0 or > MaximumFragment * 9 + 4096) return null;
        try
        {
            var match = Wrapper().Match(html);
            if (!match.Success) return null;
            var encoded = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            return PercentDecode(WebUtility.HtmlDecode(encoded)) is { } decoded ? Decode(decoded) : null;
        }
        catch (RegexMatchTimeoutException) { return null; }
    }

    private static string? PercentDecode(string text)
    {
        var decoded = new StringBuilder(Math.Min(text.Length, MaximumFragment));
        using var bytes = new MemoryStream();
        for (var cursor = 0; cursor < text.Length;)
        {
            if (text[cursor] != '%') decoded.Append(text[cursor++]);
            else
            {
                bytes.SetLength(0);
                while (cursor < text.Length && text[cursor] == '%')
                {
                    if (cursor + 2 >= text.Length || !char.IsAsciiHexDigit(text[cursor + 1]) ||
                        !char.IsAsciiHexDigit(text[cursor + 2])) return null;
                    bytes.WriteByte((byte)((Hex(text[cursor + 1]) << 4) + Hex(text[cursor + 2])));
                    cursor += 3;
                    if (bytes.Length > MaximumFragment * 4) return null;
                }
                try { decoded.Append(StrictUtf8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length)); }
                catch (DecoderFallbackException) { return null; }
            }
            if (decoded.Length > MaximumFragment) return null;
        }
        return decoded.ToString();

        static int Hex(char ch) => char.IsAsciiDigit(ch) ? ch - '0' : char.ToUpperInvariant(ch) - 'A' + 10;
    }

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement element, string name, int limit, bool nonempty = false) =>
        Property(element, name) is { ValueKind: JsonValueKind.String } value &&
        value.GetString() is { } text && text.Length <= limit && (!nonempty ||
            !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl)) ? text : null;

    private static int? Number(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var result) ? result : null;

    [GeneratedRegex("""<(?:pre|div)\s+data-t3-context-fragment=(?:"([^"]+)"|'([^']+)')(?=[\s>])""",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 100)]
    private static partial Regex Wrapper();
}
