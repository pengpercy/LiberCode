using System.Globalization;
using Avalonia;
using Avalonia.Platform;

namespace LiberCode.ViewModels;

internal static class UiText
{
    private static readonly Lazy<IReadOnlyDictionary<string, string>> English = new(ReadTranslations);
    public static bool IsEnglish { get; private set; }
    internal static string LanguagePreference { get; private set; } = "跟随系统";

    internal static CultureInfo UsageNumberCulture => LanguagePreference switch
    {
        "English" => CultureInfo.GetCultureInfo("en-US"),
        "跟随系统" => CultureInfo.CurrentCulture,
        _ => CultureInfo.GetCultureInfo("zh-CN")
    };

    public static string T(string value) => IsEnglish && English.Value.TryGetValue(value, out var text) ? text : value;

    public static void SetLanguage(string language)
    {
        LanguagePreference = language;
        IsEnglish = language == "English" || language == "跟随系统" &&
            !CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        if (Application.Current is { } app)
        {
            // Dynamic resources refresh both native windows, including menus and open popups.
            foreach (var (key, value) in English.Value)
                app.Resources["ui:" + key] = IsEnglish ? value : key;
        }
    }

    private static IReadOnlyDictionary<string, string> ReadTranslations()
    {
        using var stream = AssetLoader.Open(new Uri("avares://LiberCode/Assets/UiStrings.tsv"));
        using var reader = new StreamReader(stream);
        var translations = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            var divider = line.IndexOf('\t');
            if (divider > 0)
                translations[line[..divider]] = line[(divider + 1)..];
        }
        return translations;
    }
}
