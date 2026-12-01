using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LiberCode.ViewModels;

public sealed partial class ProjectOption(string id, string name, string device, string location, ProjectIconAppearance? customIcon = null)
    : ObservableObject
{
    private readonly ProjectIconAppearance _automaticIcon = ProjectIconAppearance.FromProjectName(name);
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Device { get; } = device;
    public string Location { get; } = location;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Icon), nameof(HasCustomIcon))]
    private ProjectIconAppearance? _customIcon = customIcon;

    public ProjectIconAppearance Icon => CustomIcon ?? _automaticIcon;
    public bool HasCustomIcon => CustomIcon is not null;
}

public enum ProjectIconKind { Monogram, Symbol, Emoji, Image }

public sealed record ProjectIconAppearance(ProjectIconKind Kind, string Value, string Color = "blue")
{
    [JsonIgnore]
    public Bitmap? Image { get; init; }

    internal static string SettingKey(string projectId) => $"project.icon:{projectId}";

    internal string Serialize() => JsonSerializer.Serialize(this, ProjectIconJsonContext.Default.ProjectIconAppearance);

    internal static ProjectIconAppearance? Read(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        try
        {
            var icon = JsonSerializer.Deserialize(value, ProjectIconJsonContext.Default.ProjectIconAppearance);
            if (icon is null || string.IsNullOrEmpty(icon.Value))
                return null;
            if (icon.Kind != ProjectIconKind.Image)
                return Enum.IsDefined(icon.Kind) ? icon : null;

            using var stream = new MemoryStream(Convert.FromBase64String(icon.Value));
            return icon with { Image = new Bitmap(stream) };
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException)
        {
            // An unusable override must never prevent the project or its sessions from opening.
            return null;
        }
    }

    public static ProjectIconAppearance FromProjectName(string name)
    {
        var normalized = name.Normalize(NormalizationForm.FormKC).Trim();
        var seed = normalized.Length == 0 ? "project" : normalized.ToLowerInvariant();
        var colorIndex = 0;
        foreach (var rune in seed.EnumerateRunes())
            colorIndex = (colorIndex * 31 + rune.Value) % ProjectIconPalette.Colors.Length;

        // Use the first and last words (or the ends of a single word). A digit in the
        // first word takes precedence, and CJK projects use one glyph at sidebar sizes.
        var words = new List<List<string>>();
        List<string>? current = null;
        foreach (var glyph in Glyphs(normalized))
        {
            if (!IsMonogramLetter(glyph))
            {
                current = null;
                continue;
            }
            if (current is null)
                words.Add(current = []);
            current.Add(glyph);
        }

        var text = "PR";
        if (words.Count > 0)
        {
            var firstWord = words[0];
            var first = firstWord[0];
            text = IsCjk(Rune.GetRuneAt(first, 0).Value) ? first : UpperInitial(first) + UpperInitial(
                firstWord.Skip(1).FirstOrDefault(glyph => Rune.IsNumber(Rune.GetRuneAt(glyph, 0))) ??
                (words.Count > 1 ? words[^1][0] : firstWord[^1]));
        }
        return new(ProjectIconKind.Monogram, text, ProjectIconPalette.Colors[colorIndex].Name);
    }

    private static bool IsCjk(int codePoint) => codePoint is
        >= 0x3040 and <= 0x30FF or >= 0x31F0 and <= 0x31FF or >= 0x1B000 and <= 0x1B16F or
        >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or
        >= 0x20000 and <= 0x323AF or >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F or
        >= 0xA960 and <= 0xA97F or >= 0xAC00 and <= 0xD7FF;

    private static string UpperInitial(string glyph) => StringInfo.GetNextTextElement(glyph == "ß" ? "SS" : glyph.ToUpperInvariant());

    internal static IEnumerable<string> Glyphs(string text)
    {
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
            yield return elements.GetTextElement();
    }

    internal static bool IsMonogramLetter(string glyph)
    {
        var rune = Rune.GetRuneAt(glyph, 0);
        return Rune.IsLetter(rune) || Rune.IsNumber(rune);
    }
}

[JsonSerializable(typeof(ProjectIconAppearance))]
internal sealed partial class ProjectIconJsonContext : JsonSerializerContext;

internal static class ProjectIconPalette
{
    internal static readonly (string Name, string Label, uint Light, uint Dark)[] Colors =
    [
        ("gray", "灰色", 0xFF4B5563, 0xFF9CA3AF), ("red", "红色", 0xFFDC2626, 0xFFF87171),
        ("orange", "橙色", 0xFFEA580C, 0xFFFB923C), ("amber", "琥珀色", 0xFFD97706, 0xFFFBBF24),
        ("yellow", "黄色", 0xFFCA8A04, 0xFFFACC15), ("lime", "青柠色", 0xFF65A30D, 0xFFA3E635),
        ("green", "绿色", 0xFF16A34A, 0xFF4ADE80), ("emerald", "翡翠色", 0xFF059669, 0xFF34D399),
        ("teal", "蓝绿色", 0xFF0D9488, 0xFF2DD4BF), ("cyan", "青色", 0xFF0891B2, 0xFF22D3EE),
        ("sky", "天蓝色", 0xFF0284C7, 0xFF38BDF8), ("blue", "蓝色", 0xFF2563EB, 0xFF60A5FA),
        ("indigo", "靛蓝色", 0xFF4F46E5, 0xFF818CF8), ("violet", "紫罗兰色", 0xFF7C3AED, 0xFFA78BFA),
        ("purple", "紫色", 0xFF9333EA, 0xFFC084FC), ("fuchsia", "品红色", 0xFFC026D3, 0xFFE879F9),
        ("pink", "粉色", 0xFFDB2777, 0xFFF472B6), ("rose", "玫瑰色", 0xFFE11D48, 0xFFFB7185)
    ];
}
