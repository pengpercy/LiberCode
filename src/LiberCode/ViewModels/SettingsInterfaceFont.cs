using System.Data.Common;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string InterfaceFontKey = "appearance.interface-font";
    private const string InterfaceMonospaceAlias = "monospace";
    private static readonly string[] PreferredInterfaceMonospaceFamilies =
        ["SF Mono", "Menlo", "Consolas", "Cascadia Mono", "DejaVu Sans Mono", "Liberation Mono", "Noto Sans Mono"];
    private string _savedInterfaceFontName = "";
    private Action<string, string>? _saveInterfaceFont;
    private bool _unavailableSavedFont;
    private string _interfaceFontDraft = "";
    private string _interfaceFontErrorText = "";

    internal FontFamily? InterfaceFontOverride { get; private set; }
    public bool CanResetInterfaceFont => InterfaceFontOverride is not null || _unavailableSavedFont;

    public string InterfaceFontDraft
    {
        get => _interfaceFontDraft;
        set { if (SetProperty(ref _interfaceFontDraft, value ?? "")) InterfaceFontErrorText = ""; }
    }

    public string InterfaceFontErrorText
    {
        get => _interfaceFontErrorText;
        private set { if (SetProperty(ref _interfaceFontErrorText, value)) OnPropertyChanged(nameof(HasInterfaceFontError)); }
    }

    public bool HasInterfaceFontError => InterfaceFontErrorText.Length > 0;

    internal void BindInterfaceFont(Func<string, string?> read, Action<string, string> write)
    {
        _saveInterfaceFont = write;
        var saved = read(InterfaceFontKey)?.Trim() ?? "";
        var resolved = ResolveInterfaceFont(saved);
        InterfaceFontOverride = resolved?.Family;
        // Keep a generic preference separate from the actual system face. A
        // font can disappear between launches; never apply an unavailable value.
        _unavailableSavedFont = InterfaceFontOverride is null && IsFamilyName(saved);
        _savedInterfaceFontName = resolved?.Name ?? (_unavailableSavedFont ? saved : "");
        InterfaceFontDraft = _savedInterfaceFontName;
        if (_unavailableSavedFont) InterfaceFontErrorText = UiText.T("本机无法使用此字体。");
    }

    private static bool IsFamilyName(string value) =>
        value.Length is > 0 and <= 128 && !value.Any(char.IsControl) &&
        value.IndexOfAny([':', '#', ',', '/', '\\']) < 0;

    // Avalonia also enumerates failed system font lookups. Probe the collection directly:
    // FontManager may silently resolve an unkeyed name to the application default instead.
    private static bool CanRenderInterfaceFont(string name, bool fixedPitch = false)
    {
        var fonts = FontManager.Current.SystemFonts;
        try
        {
            return fonts.TryGetGlyphTypeface(name, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal, out var glyph) &&
                (!fixedPitch || glyph.Metrics.IsFixedPitch);
        }
        // SKTypeface.GetTableTags throws a plain Exception for a face without readable font tables.
        catch (Exception error) when (error.GetType() == typeof(Exception) &&
            error.Message == "Unable to read the tables for the file.")
        {
            return false;
        }
    }

    internal static string[] InstalledInterfaceFonts()
    {
        // Probing a name can add aliases to SystemFonts. Snapshot before any lookups.
        var names = FontManager.Current.SystemFonts.Select(font => font.Name)
            .Where(name => IsFamilyName(name) && name.Trim() == name)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return names.Where(name => CanRenderInterfaceFont(name))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static (string Name, FontFamily Family)? ResolveInterfaceFont(string value)
    {
        // Never construct a FontFamily from free text (resource paths, URIs, fallback lists).
        if (!IsFamilyName(value)) return null;
        var fonts = FontManager.Current.SystemFonts;
        if (!value.Equals(InterfaceMonospaceAlias, StringComparison.OrdinalIgnoreCase))
        {
            var literal = fonts.FirstOrDefault(font => string.Equals(font.Name, value, StringComparison.OrdinalIgnoreCase) &&
                CanRenderInterfaceFont(font.Name));
            return literal is null ? null : (literal.Name, literal);
        }

        // The alias is an application preference, not a font name passed to
        // Avalonia's default fallback. Apply only a real usable fixed-pitch face.
        var installed = fonts.Where(font => IsFamilyName(font.Name) && font.Name.Trim() == font.Name &&
                !font.Name.Equals(InterfaceMonospaceAlias, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(font => font.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(font => font.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var preferred in PreferredInterfaceMonospaceFamilies)
            if (installed.FirstOrDefault(font => font.Name.Equals(preferred, StringComparison.OrdinalIgnoreCase)) is { } family &&
                CanRenderInterfaceFont(family.Name, fixedPitch: true))
                return (InterfaceMonospaceAlias, family);
        var fallback = installed.FirstOrDefault(font => CanRenderInterfaceFont(font.Name, fixedPitch: true));
        return fallback is null ? null : (InterfaceMonospaceAlias, fallback);
    }

    internal void CommitInterfaceFont(bool finishEditing)
    {
        var name = InterfaceFontDraft.Trim();
        var previous = _savedInterfaceFontName;
        var next = previous == InterfaceMonospaceAlias &&
            name.Equals(InterfaceMonospaceAlias, StringComparison.OrdinalIgnoreCase) && InterfaceFontOverride is { } applied
                ? (Name: InterfaceMonospaceAlias, Family: applied) : ResolveInterfaceFont(name);
        if (name.Length > 0 && next is null)
        {
            InterfaceFontErrorText = UiText.T("本机无法使用此字体。");
            return;
        }
        var canonical = next?.Name ?? "";
        if (canonical != previous || _unavailableSavedFont)
        {
            try { _saveInterfaceFont?.Invoke(InterfaceFontKey, canonical); }
            catch (DbException)
            {
                InterfaceFontErrorText = UiText.T("未能保存界面字体。请重试。");
                return;
            }
            _unavailableSavedFont = false;
            _savedInterfaceFontName = canonical;
            InterfaceFontOverride = next?.Family;
            OnPropertyChanged(nameof(InterfaceFontOverride));
            OnPropertyChanged(nameof(CanResetInterfaceFont));
        }
        InterfaceFontErrorText = "";
        // A pause between words must not strip the space under the caret.
        if (finishEditing) InterfaceFontDraft = canonical;
    }

    [RelayCommand]
    private void ResetInterfaceFont()
    {
        InterfaceFontDraft = "";
        CommitInterfaceFont(finishEditing: true);
    }
}
