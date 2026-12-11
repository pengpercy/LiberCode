namespace LiberCode.Core.Composer;

public static class LocalDictationLanguage
{
    public static string Normalize(string? value) => value switch
    {
        "zh" or "en" or "fr" or "de" or "es" or "it" or "ja" or "ko" or "pt" => value,
        _ => "auto"
    };
}
