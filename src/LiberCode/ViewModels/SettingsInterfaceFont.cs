using System.Data.Common;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string InterfaceFontKey = "appearance.interface-font";
    private Action<string, string>? _saveInterfaceFont;
    private string _interfaceFontDraft = "";
    private string _interfaceFontErrorText = "";

    internal FontFamily? InterfaceFontOverride { get; private set; }
    public bool CanResetInterfaceFont => InterfaceFontOverride is not null;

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
        InterfaceFontOverride = InstalledFamily(read(InterfaceFontKey)?.Trim() ?? "");
        InterfaceFontDraft = InterfaceFontOverride?.Name ?? "";
    }

    private static bool IsFamilyName(string value) =>
        value.Length is > 0 and <= 128 && !value.Any(char.IsControl) &&
        value.IndexOfAny([':', '#', ',', '/', '\\']) < 0;

    internal static string[] InstalledInterfaceFonts() =>
        FontManager.Current.SystemFonts.Select(font => font.Name)
            .Where(name => IsFamilyName(name) && name.Trim() == name)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();

    private static FontFamily? InstalledFamily(string value)
    {
        // Never construct a FontFamily from free text (resource paths, URIs, fallback lists).
        if (!IsFamilyName(value)) return null;
        return FontManager.Current.SystemFonts.FirstOrDefault(font =>
            string.Equals(font.Name, value, StringComparison.OrdinalIgnoreCase));
    }

    internal void CommitInterfaceFont(bool finishEditing)
    {
        var name = InterfaceFontDraft.Trim();
        var previous = InterfaceFontOverride?.Name ?? "";
        var next = string.Equals(name, previous, StringComparison.OrdinalIgnoreCase) ? InterfaceFontOverride : InstalledFamily(name);
        if (name.Length > 0 && next is null)
        {
            InterfaceFontErrorText = UiText.T("本机未安装此字体。");
            return;
        }
        var canonical = next?.Name ?? "";
        if (canonical != previous)
        {
            try { _saveInterfaceFont?.Invoke(InterfaceFontKey, canonical); }
            catch (DbException)
            {
                InterfaceFontErrorText = UiText.T("未能保存界面字体。请重试。");
                return;
            }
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
