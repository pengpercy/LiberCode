using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Core.Projects;
using LiberCode.Core.Git;

namespace LiberCode.ViewModels;

public sealed partial class ProjectOption(string id, string name, string device, string location,
    ProjectIconAppearance? customIcon = null, ProjectConfiguration? configuration = null)
    : ObservableObject
{
    private ProjectIconAppearance? _automaticIcon;
    public string Id { get; } = id;
    public string Name => Configuration.Title ?? name;
    public string Device => Configuration.RemoteHost ?? device;
    public string CheckoutLabel => IsRemote ? $"{Device} · {Location}" : Location;
    public string Location { get; } = location;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Icon), nameof(IsArchived))]
    private ProjectConfiguration _configuration = configuration ?? new();

    public bool IsArchived => Configuration.Archived;
    public bool IsRemote => Configuration.RemoteHost is { Length: > 0 };
    internal GitCheckoutIdentity? CheckoutIdentity { get; set; }
    internal string GroupKey => CheckoutIdentity is { } identity && Configuration.CheckoutGrouping != "separate"
        ? Configuration.CheckoutGrouping == "repository" ? $"repository:{identity.Repository}" : $"path:{identity.Repository}:{identity.RelativePath}"
        : $"project:{Id}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Icon), nameof(HasCustomIcon), nameof(IconDescription))]
    private ProjectIconAppearance? _customIcon = customIcon;

    public ProjectIconAppearance Icon => CustomIcon is { } icon && (icon.Kind != ProjectIconKind.File || icon.Image is not null)
        ? icon
        : _automaticIcon ??= (IsRemote ? null : ProjectFavicon.FindAutomatic(Location)) ?? ProjectIconAppearance.FromProjectName(Name);
    public bool HasCustomIcon => CustomIcon is not null;
    public string IconDescription => CustomIcon switch
    {
        { Kind: ProjectIconKind.Symbol or ProjectIconKind.Monogram } icon =>
            $"{ProjectIconAppearance.LucideName(icon.Value)} · {UiText.T(ProjectIconPalette.Colors.FirstOrDefault(color => color.Name == icon.Color).Label ?? icon.Color)}",
        { Kind: ProjectIconKind.Emoji or ProjectIconKind.File } icon => icon.Value,
        { Kind: ProjectIconKind.Image } => UiText.T("图像文件"),
        _ => UiText.T("自动")
    };

    internal void SetIcon(ProjectIconAppearance? icon)
    {
        if (icon is null) _automaticIcon = null;
        CustomIcon = icon;
    }

    internal void ApplyConfiguration(ProjectConfiguration value)
    {
        if (value.Title != Configuration.Title) _automaticIcon = null;
        Configuration = value;
    }
}

public enum ProjectIconKind { Monogram, Symbol, Emoji, Image, File }

public sealed partial record ProjectIconAppearance(ProjectIconKind Kind, string Value, string Color = "blue")
{
    [JsonIgnore]
    public Bitmap? Image { get; init; }

    // Only a successfully validated conventional automatic SVG owns a pair.
    // Neither image is serialized and a badge never disposes shared caches.
    [JsonIgnore]
    public Bitmap? DarkImage { get; init; }

    internal static string SettingKey(string projectId) => $"project.icon:{projectId}";

    internal string Serialize() => JsonSerializer.Serialize(this, ProjectIconJsonContext.Default.ProjectIconAppearance);

    internal static ProjectIconAppearance? Read(string? value, string projectLocation)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        try
        {
            var icon = JsonSerializer.Deserialize(value, ProjectIconJsonContext.Default.ProjectIconAppearance);
            if (icon is null || string.IsNullOrEmpty(icon.Value))
                return null;
            if (icon.Kind == ProjectIconKind.File)
                return ProjectFavicon.ReadFile(projectLocation, icon.Value) ?? icon;
            if (icon.Kind != ProjectIconKind.Image)
                return Enum.IsDefined(icon.Kind) ? icon : null;

            using var stream = new MemoryStream(Convert.FromBase64String(icon.Value));
            return icon with { Image = new Bitmap(stream) };
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException or IOException)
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
        foreach (var glyph in AutomaticGlyphs(normalized))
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
            text = IsCjk(Rune.GetRuneAt(first, 0).Value) ||
                words.Count == 1 && firstWord.Count == 1 && IsChakmaConjunct(first)
                ? first : UpperInitial(first) + UpperInitial(
                firstWord.Skip(1).FirstOrDefault(glyph => Rune.IsNumber(Rune.GetRuneAt(glyph, 0))) ??
                (words.Count > 1 ? words[^1][0] : firstWord[^1]));
        }
        return new(ProjectIconKind.Monogram, text, ProjectIconPalette.Colors[colorIndex].Name);
    }

    private static bool IsCjk(int codePoint) => codePoint is
        0x3006 or >= 0x3040 and <= 0x30FF or >= 0x31F0 and <= 0x31FF or >= 0x1B000 and <= 0x1B16F or
        >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or
        >= 0x20000 and <= 0x323AF or >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F or
        >= 0xA960 and <= 0xA97F or >= 0xAC00 and <= 0xD7FF;

    private const string ChakmaVirama = "\U00011133";
    private static bool IsChakmaConsonant(Rune rune) => rune.Value is >= 0x11107 and <= 0x11126 or 0x11144 or 0x11147;

    private static bool IsChakmaConjunct(string glyph) => IsChakmaConsonant(Rune.GetRuneAt(glyph, 0)) &&
        glyph.Contains(ChakmaVirama, StringComparison.Ordinal) && glyph.EnumerateRunes().Count(IsChakmaConsonant) > 1;

    private static string UpperInitial(string glyph) => IsChakmaConjunct(glyph) ? glyph :
        StringInfo.GetNextTextElement(glyph == "ß" ? "SS" : glyph.ToUpperInvariant());

    // Some runtime segmenters split Chakma virama clusters. Only join within
    // the same script, without changing the segmentation used by custom icons.
    private static IEnumerable<string> AutomaticGlyphs(string source)
    {
        for (var index = 0; index < source.Length;)
        {
            var end = index + StringInfo.GetNextTextElementLength(source, index);
            if (IsChakmaConsonant(Rune.GetRuneAt(source, index)))
                while (end < source.Length && EndsWithChakmaJoin(source, index, end))
                {
                    var next = source[end] == '\u200D' ? end + 1 : end;
                    if (next >= source.Length || !IsChakmaConsonant(Rune.GetRuneAt(source, next))) break;
                    end = next + StringInfo.GetNextTextElementLength(source, next);
                }
            yield return source[index..end];
            index = end;
        }

        static bool EndsWithChakmaJoin(string source, int start, int end)
        {
            if (source[end - 1] == '\u200D') end--;
            return source.AsSpan(start, end - start).EndsWith(ChakmaVirama, StringComparison.Ordinal);
        }
    }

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

    internal static bool IsValidMonogram(string value) => value.Length is > 0 and <= 32 &&
        IsMonogramLetter(value) && Glyphs(value).Count() <= 2 && value.EnumerateRunes().All(rune =>
            Rune.IsLetter(rune) || Rune.IsNumber(rune) || rune.Value is 0x200C or 0x200D ||
            Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);

    internal static string? FirstEmoji(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        var glyph = StringInfo.GetNextTextElement(trimmed);
        if (glyph.Length > 32) return null;
        var codePoints = glyph.EnumerateRunes().ToArray();
        if (codePoints.Any(rune => IsExtendedPictographic(rune.Value)) ||
            (codePoints.Length == 2 && codePoints.All(rune => rune.Value is >= 0x1F1E6 and <= 0x1F1FF)) ||
            (glyph[0] is '#' or '*' or >= '0' and <= '9' && (glyph[1..] is "\u20E3" or "\uFE0F\u20E3")))
            return glyph;
        return null;
    }

    // Unicode Extended_Pictographic values used by the first-grapheme emoji picker.
    private static bool IsExtendedPictographic(int value) => value is
        0xA9 or 0xAE or 0x203C or 0x2049 or
        0x2122 or 0x2139 or >= 0x2194 and <= 0x2199 or >= 0x21A9 and <= 0x21AA or
        >= 0x231A and <= 0x231B or 0x2328 or 0x23CF or >= 0x23E9 and <= 0x23F3 or
        >= 0x23F8 and <= 0x23FA or 0x24C2 or >= 0x25AA and <= 0x25AB or 0x25B6 or
        0x25C0 or >= 0x25FB and <= 0x25FE or >= 0x2600 and <= 0x2604 or 0x260E or
        0x2611 or >= 0x2614 and <= 0x2615 or 0x2618 or 0x261D or
        0x2620 or >= 0x2622 and <= 0x2623 or 0x2626 or 0x262A or
        >= 0x262E and <= 0x262F or >= 0x2638 and <= 0x263A or 0x2640 or 0x2642 or
        >= 0x2648 and <= 0x2653 or >= 0x265F and <= 0x2660 or 0x2663 or >= 0x2665 and <= 0x2666 or
        0x2668 or 0x267B or >= 0x267E and <= 0x267F or >= 0x2692 and <= 0x2697 or
        0x2699 or >= 0x269B and <= 0x269C or >= 0x26A0 and <= 0x26A1 or 0x26A7 or
        >= 0x26AA and <= 0x26AB or >= 0x26B0 and <= 0x26B1 or >= 0x26BD and <= 0x26BE or >= 0x26C4 and <= 0x26C5 or
        0x26C8 or >= 0x26CE and <= 0x26CF or 0x26D1 or >= 0x26D3 and <= 0x26D4 or
        >= 0x26E9 and <= 0x26EA or >= 0x26F0 and <= 0x26F5 or >= 0x26F7 and <= 0x26FA or 0x26FD or
        0x2702 or 0x2705 or >= 0x2708 and <= 0x270D or 0x270F or
        0x2712 or 0x2714 or 0x2716 or 0x271D or
        0x2721 or 0x2728 or >= 0x2733 and <= 0x2734 or 0x2744 or
        0x2747 or 0x274C or 0x274E or >= 0x2753 and <= 0x2755 or
        0x2757 or >= 0x2763 and <= 0x2764 or >= 0x2795 and <= 0x2797 or 0x27A1 or
        0x27B0 or 0x27BF or >= 0x2934 and <= 0x2935 or >= 0x2B05 and <= 0x2B07 or
        >= 0x2B1B and <= 0x2B1C or 0x2B50 or 0x2B55 or 0x3030 or
        0x303D or 0x3297 or 0x3299 or 0x1F004 or
        >= 0x1F02C and <= 0x1F02F or >= 0x1F094 and <= 0x1F09F or >= 0x1F0AF and <= 0x1F0B0 or 0x1F0C0 or
        >= 0x1F0CF and <= 0x1F0D0 or >= 0x1F0F6 and <= 0x1F0FF or >= 0x1F170 and <= 0x1F171 or >= 0x1F17E and <= 0x1F17F or
        0x1F18E or >= 0x1F191 and <= 0x1F19A or >= 0x1F1AE and <= 0x1F1E5 or >= 0x1F201 and <= 0x1F20F or
        0x1F21A or 0x1F22F or >= 0x1F232 and <= 0x1F23A or >= 0x1F23C and <= 0x1F23F or
        >= 0x1F249 and <= 0x1F25F or >= 0x1F266 and <= 0x1F321 or >= 0x1F324 and <= 0x1F393 or >= 0x1F396 and <= 0x1F397 or
        >= 0x1F399 and <= 0x1F39B or >= 0x1F39E and <= 0x1F3F0 or >= 0x1F3F3 and <= 0x1F3F5 or >= 0x1F3F7 and <= 0x1F3FA or
        >= 0x1F400 and <= 0x1F4FD or >= 0x1F4FF and <= 0x1F53D or >= 0x1F549 and <= 0x1F54E or >= 0x1F550 and <= 0x1F567 or
        >= 0x1F56F and <= 0x1F570 or >= 0x1F573 and <= 0x1F57A or 0x1F587 or >= 0x1F58A and <= 0x1F58D or
        0x1F590 or >= 0x1F595 and <= 0x1F596 or >= 0x1F5A4 and <= 0x1F5A5 or 0x1F5A8 or
        >= 0x1F5B1 and <= 0x1F5B2 or 0x1F5BC or >= 0x1F5C2 and <= 0x1F5C4 or >= 0x1F5D1 and <= 0x1F5D3 or
        >= 0x1F5DC and <= 0x1F5DE or 0x1F5E1 or 0x1F5E3 or 0x1F5E8 or
        0x1F5EF or 0x1F5F3 or >= 0x1F5FA and <= 0x1F64F or >= 0x1F680 and <= 0x1F6C5 or
        >= 0x1F6CB and <= 0x1F6D2 or >= 0x1F6D5 and <= 0x1F6E5 or 0x1F6E9 or >= 0x1F6EB and <= 0x1F6F0 or
        >= 0x1F6F3 and <= 0x1F6FF or >= 0x1F7DA and <= 0x1F7FF or >= 0x1F80C and <= 0x1F80F or >= 0x1F848 and <= 0x1F84F or
        >= 0x1F85A and <= 0x1F85F or >= 0x1F888 and <= 0x1F88F or >= 0x1F8AE and <= 0x1F8AF or >= 0x1F8BC and <= 0x1F8BF or
        >= 0x1F8C2 and <= 0x1F8CF or >= 0x1F8D9 and <= 0x1F8FF or >= 0x1F90C and <= 0x1F93A or >= 0x1F93C and <= 0x1F945 or
        >= 0x1F947 and <= 0x1F9FF or >= 0x1FA58 and <= 0x1FA5F or >= 0x1FA6E and <= 0x1FAFF or >= 0x1FC00 and <= 0x1FFFD;

    internal static string LucideName(string oldName) => oldName switch
    {
        "FolderGit2Icon" => "folder-git-2", "CodeIcon" => "code-2", "TerminalIcon" => "terminal", "GlobeIcon" => "globe",
        "BotIcon" => "bot", "StarIcon" => "star", "DeviceIcon" => "smartphone", "MonitorIcon" => "monitor",
        "CloudUploadIcon" => "cloud-upload", "BranchIcon" => "git-branch", "LockIcon" => "lock", "ShieldIcon" => "shield",
        "ChartIcon" => "chart-no-axes-column", "BoltIcon" => "zap", "SettingsIcon" => "settings", "FileIcon" => "file",
        _ => oldName
    };
}

[JsonSerializable(typeof(ProjectIconAppearance))]
internal sealed partial class ProjectIconJsonContext : JsonSerializerContext;

internal static class ProjectIconCustomColor
{
    internal static bool TryRead(string? text, out Color color)
    {
        color = default;
        if (text is not { Length: 7 } || text[0] != '#') return false;
        foreach (var ch in text.AsSpan(1))
            if (!char.IsAsciiHexDigit(ch)) return false;
        if (!uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
            return false;
        color = Color.FromUInt32(0xff000000u | rgb);
        return true;
    }

    internal static string Format(Color color) =>
        string.Create(CultureInfo.InvariantCulture, $"#{color.R:x2}{color.G:x2}{color.B:x2}");
}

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
