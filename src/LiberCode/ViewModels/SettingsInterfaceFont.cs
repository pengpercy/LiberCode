using System.Data.Common;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string InterfaceFontKey = "appearance.interface-font";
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
        InterfaceFontOverride = InstalledFamily(saved);
        // A font can disappear between launches. Keep the setting editable, never apply it to a window.
        _unavailableSavedFont = InterfaceFontOverride is null && IsFamilyName(saved);
        InterfaceFontDraft = InterfaceFontOverride?.Name ?? (_unavailableSavedFont ? saved : "");
        if (_unavailableSavedFont) InterfaceFontErrorText = UiText.T("本机无法使用此字体。");
    }

    private static bool IsFamilyName(string value) =>
        value.Length is > 0 and <= 128 && !value.Any(char.IsControl) &&
        value.IndexOfAny([':', '#', ',', '/', '\\']) < 0;

    // Avalonia also enumerates failed system font lookups. Probe the collection directly:
    // FontManager may silently resolve an unkeyed name to the application default instead.
    private static bool CanRenderInterfaceFont(string name)
    {
        var fonts = FontManager.Current.SystemFonts;
        try
        {
            return fonts.TryGetGlyphTypeface(name, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal, out _);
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
        return names.Where(CanRenderInterfaceFont)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static FontFamily? InstalledFamily(string value)
    {
        // Never construct a FontFamily from free text (resource paths, URIs, fallback lists).
        if (!IsFamilyName(value)) return null;
        return FontManager.Current.SystemFonts.FirstOrDefault(font =>
            string.Equals(font.Name, value, StringComparison.OrdinalIgnoreCase) && CanRenderInterfaceFont(font.Name));
    }

    internal void CommitInterfaceFont(bool finishEditing)
    {
        var name = InterfaceFontDraft.Trim();
        var previous = InterfaceFontOverride?.Name ?? "";
        var next = InstalledFamily(name);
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
            InterfaceFontOverride = next;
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
