using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LiberCode.Helpers;

public sealed record ImportedEditorTheme(string Name, uint CanvasRgb)
{
    internal const int MaximumBytes = 64 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public bool IsDark
    {
        get
        {
            static double Channel(uint v)
            {
                var s = (v & 255) / 255.0;
                return s <= .04045 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4);
            }
            return .2126 * Channel(CanvasRgb >> 16) + .7152 * Channel(CanvasRgb >> 8) + .0722 * Channel(CanvasRgb) < .179;
        }
    }

    internal static bool TryRead(ReadOnlyMemory<byte> data, [NotNullWhen(true)] out ImportedEditorTheme? theme) =>
        TryReadWithKind(data, out theme, out _);

    internal static bool TryReadWithKind(ReadOnlyMemory<byte> data,
        [NotNullWhen(true)] out ImportedEditorTheme? theme, out bool vsCode)
    {
        theme = null;
        vsCode = false;
        if (data.Length is 0 or > MaximumBytes) return false;
        if (data.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) data = data[3..];
        try
        {
            _ = StrictUtf8.GetCharCount(data.Span);
            using var document = JsonDocument.Parse(data, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 10
            });
            if (!Fields(document.RootElement, 4, out var root)) return false;
            // The native theme format is strict JSON, unlike the existing VS Code JSONC subset.
            // Recognize only the exact supported canvas schema; do not import additional roles.
            if (root.ContainsKey("version"))
                return TryReadNativeCanvas(data, out theme);
            if (root.Keys.Any(k => k is not ("name" or "colors" or "tokenColors" or "type")) ||
                (root.TryGetValue("type", out var type) && !IsLiteralType(type)) ||
                !root.TryGetValue("name", out var n) || n.ValueKind != JsonValueKind.String ||
                !TryNormalizeName(n.GetString(), out var name) ||
                !root.TryGetValue("colors", out var c) || !Fields(c, 15, out var colors) ||
                !colors.TryGetValue("editor.background", out var background) || !Rgb(background, out var rgb) ||
                !CanIgnoreKnownVsCodeColors(colors) ||
                (root.TryGetValue("tokenColors", out var tokens) && !CanIgnoreTokens(tokens)))
                return false;
            theme = new(name, rgb);
            vsCode = true;
            return true;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    // A source filename is a display hint only. Never store it or interpret
    // it as a path. Require an exact ASCII family slug before deriving a
    // distinct variant label, preserving the canonical declared family name.
    internal static string? FileVariantName(ImportedEditorTheme theme, string sourceName)
    {
        if (sourceName.Length is 0 or > 86) return null;
        var extension = sourceName.EndsWith(".jsonc", StringComparison.OrdinalIgnoreCase) ? 6
            : sourceName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? 5 : 0;
        if (extension == 0) return null;
        var stem = sourceName[..^extension];
        var words = stem.Split('-');
        if (words.Length < 2 || words.Any(word => word.Length == 0 || !word.All(char.IsAsciiLetterOrDigit)))
            return null;
        var label = string.Join(" ", words.Select(word => char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()));
        if (!label.StartsWith(theme.Name + " ", StringComparison.OrdinalIgnoreCase)) return null;
        var variant = theme.Name + label[theme.Name.Length..];
        return TryNormalizeName(variant, out var normalized) ? normalized : null;
    }

    private static bool TryReadNativeCanvas(ReadOnlyMemory<byte> data, [NotNullWhen(true)] out ImportedEditorTheme? theme)
    {
        theme = null;
        using var strict = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 10 });
        if (!Fields(strict.RootElement, 4, out var root) || root.Count != 4 ||
            !root.TryGetValue("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            version.GetRawText() != "1" ||
            !root.TryGetValue("name", out var rawName) || rawName.ValueKind != JsonValueKind.String ||
            !TryNormalizeName(rawName.GetString(), out var name) || name.Length > 48 ||
            !root.TryGetValue("appearance", out var appearance) || appearance.ValueKind != JsonValueKind.String ||
            appearance.GetString() is not ("light" or "dark") ||
            !root.TryGetValue("colors", out var rawColors) || !Fields(rawColors, 1, out var colors) ||
            !colors.TryGetValue("canvas", out var canvas) || !Rgb(canvas, out var rgb))
            return false;
        var candidate = new ImportedEditorTheme(name, rgb);
        if (candidate.IsDark != (appearance.GetString() == "dark")) return false;
        theme = candidate;
        return true;
    }

    internal static bool TryNormalizeName(string? raw, [NotNullWhen(true)] out string? name)
    {
        name = null;
        if (raw is null || raw.Length is 0 or > 80) return false;
        for (var i = 0; i < raw.Length;)
        {
            if (Rune.DecodeFromUtf16(raw.AsSpan(i), out var rune, out var consumed) != OperationStatus.Done ||
                Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return false;
            i += consumed;
        }
        var result = raw.Trim().Normalize(NormalizationForm.FormC);
        if (result.Length is 0 or > 80) return false;
        name = result;
        return true;
    }

    // Appearance and foreground contrast still come from the accepted
    // canvas background. Theme metadata never changes the rest of the app.
    private static bool IsLiteralType(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 24 } type &&
        type.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-');

    private static bool Fields(JsonElement element, int limit, out Dictionary<string, JsonElement> fields)
    {
        fields = new(StringComparer.Ordinal);
        if (element.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in element.EnumerateObject())
            if (fields.Count >= limit || !fields.TryAdd(property.Name, property.Value)) return false;
        return true;
    }

    private static bool Rgb(JsonElement value, out uint rgb)
    {
        rgb = 0;
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: 7 } text ||
            text[0] != '#') return false;
        foreach (var ch in text.AsSpan(1))
        {
            var digit = ch is >= '0' and <= '9' ? ch - '0' :
                ch is >= 'a' and <= 'f' ? ch - 'a' + 10 : ch is >= 'A' and <= 'F' ? ch - 'A' + 10 : -1;
            if (digit < 0) return false;
            rgb = (rgb << 4) | (uint)digit;
        }
        return true;
    }

    // The frozen common VS Code palette carries these literal roles.
    // Validate only the finite allowed keys, never apply/persist their
    // values. The editor canvas remains the sole imported color.
    private static bool CanIgnoreKnownVsCodeColors(Dictionary<string, JsonElement> colors)
    {
        foreach (var (key, value) in colors)
        {
            if (key is "list.hoverBackground" or "list.activeSelectionBackground")
            {
                // The two list overlays may include an alpha byte. Opaque
                // colors are also valid here; no other role accepts alpha.
                if (!Rgb(value, out _) && !IsLiteralAlphaColor(value)) return false;
                continue;
            }
            if (key is not ("editor.background" or "editor.foreground" or "foreground" or
                "sideBar.background" or "sideBar.foreground" or "sideBar.border" or "focusBorder" or
                "button.background" or "button.foreground" or "input.border" or "input.placeholderForeground" or
                "terminal.background" or "terminal.foreground") || !Rgb(value, out _)) return false;
        }
        return true;
    }

    private static bool IsLiteralAlphaColor(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: 9 } text || text[0] != '#')
            return false;
        foreach (var ch in text.AsSpan(1))
            if (ch is not (>= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F')) return false;
        return true;
    }

    // Accept only bounded literal token metadata, but never apply or persist it.
    private static bool CanIgnoreTokens(JsonElement tokens)
    {
        if (tokens.ValueKind != JsonValueKind.Array || tokens.GetArrayLength() > 128) return false;
        foreach (var token in tokens.EnumerateArray())
        {
            if (!Fields(token, 2, out var data) || data.Keys.Any(k => k is not ("scope" or "settings")) ||
                !data.TryGetValue("settings", out var raw) || !Fields(raw, 2, out var settings)) return false;
            if (data.TryGetValue("scope", out var scope) && !ValidScope(scope)) return false;
            foreach (var (key, value) in settings)
                if (key == "foreground" ? !Rgb(value, out _) :
                    key != "fontStyle" || value.ValueKind != JsonValueKind.String ||
                    value.GetString() is not ("" or "italic" or "bold" or "underline" or "strikethrough"))
                    return false;
        }
        return true;
    }

    private static bool ValidScope(JsonElement scope)
    {
        if (scope.ValueKind == JsonValueKind.Array)
            return scope.GetArrayLength() is > 0 and <= 16 && scope.EnumerateArray().All(ValidSingleScope);
        return ValidSingleScope(scope);
    }

    private static bool ValidSingleScope(JsonElement scope) =>
        scope.ValueKind == JsonValueKind.String && scope.GetString() is { Length: > 0 and <= 96 } value &&
        value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or ' ' or '_' or '-' or ',');
}
