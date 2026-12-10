using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Display alias for a catalog label in the handoff UI; never interprets a model ID.</summary>
public static partial class HandoffModelLabel
{
    private static readonly string[] FamilyPrefixes = ["Claude ", "GPT-", "GPT ", "Gemini ", "Muse ", "Grok "];
    private static readonly HashSet<string> VariantWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "pro", "flash", "mini", "max", "lite", "nano", "ultra", "plus", "fast", "turbo",
        "preview", "latest", "thinking", "reasoning", "build", "code", "image", "vision",
        "audio", "live", "custom", "tools", "exp", "experimental", "chat", "tts", "stt",
        "non", "transcribe"
    };

    public static string? ShortName(string label, ProviderDriverKind driver, string? catalogShortName = null)
    {
        if (!string.IsNullOrEmpty(catalogShortName)) return catalogShortName;
        if (label.Length is 0 or > 512) return null;
        var unprefixed = VendorPrefix().Replace(label, "", 1);
        var prefix = FamilyPrefixes.FirstOrDefault(value => unprefixed.StartsWith(value, StringComparison.Ordinal));
        if (prefix is not null)
        {
            var rest = unprefixed[prefix.Length..].Trim();
            if (ContainsModelWords(rest, allowVariant: IsNativeFamily(driver, prefix)))
                return rest.Any(char.IsWhiteSpace) ? rest : rest.Replace('-', ' ');
        }
        return unprefixed != label && ContainsModelWords(unprefixed, allowVariant: false) ? unprefixed : null;
    }

    private static bool ContainsModelWords(string label, bool allowVariant) =>
        WordSeparator().Split(Parenthetical().Replace(label, " ")).Any(word =>
            word.Length > 0 && !VersionToken().IsMatch(word) && (allowVariant || !VariantWords.Contains(word)));

    private static bool IsNativeFamily(ProviderDriverKind driver, string prefix) => driver switch
    {
        ProviderDriverKind.Codex => prefix is "GPT-" or "GPT ",
        ProviderDriverKind.Claude => prefix == "Claude ",
        ProviderDriverKind.Antigravity => prefix == "Gemini ",
        ProviderDriverKind.Cursor => prefix == "Grok ",
        ProviderDriverKind.Muse => prefix == "Muse ",
        _ => false
    };

    [GeneratedRegex(@"^[A-Z][A-Za-z0-9_.&\- ]{0,24}: (?=\S)", RegexOptions.CultureInvariant)]
    private static partial Regex VendorPrefix();

    [GeneratedRegex(@"\([^\r\n\u2028\u2029]*?\)", RegexOptions.NonBacktracking)]
    private static partial Regex Parenthetical();

    [GeneratedRegex(@"[\s-]+", RegexOptions.NonBacktracking)]
    private static partial Regex WordSeparator();

    [GeneratedRegex(@"^[vV]?[0-9]+(?:\.[0-9]+)*[a-zA-Z]?$", RegexOptions.NonBacktracking)]
    private static partial Regex VersionToken();
}
