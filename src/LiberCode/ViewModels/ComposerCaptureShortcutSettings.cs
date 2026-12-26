using System.Data.Common;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using LiberCode.Views;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string ComposerCaptureShortcutKey = "keybindings:composer.captureScreenshot";
    private const string CaptureShortcutHelp = "仅在 Linux 的 LiberCode 主输入框获得焦点时触发区域截图；应用或项目已有命令优先，不注册桌面全局快捷键。";
    private Action<string, string>? _writeComposerCaptureShortcut;
    private ComposerCaptureShortcut? _composerCaptureShortcut;
    public SettingRowViewModel ComposerCaptureShortcutRow { get; } =
        new("区域截图快捷键", CaptureShortcutHelp, "off");
    [ObservableProperty] private string _composerCaptureShortcutText = "off";
    public bool CanConfigureComposerCaptureShortcut => OperatingSystem.IsLinux() && _writeComposerCaptureShortcut is not null;
    public IReadOnlyList<string> ComposerCaptureShortcutKeycaps => _composerCaptureShortcut?.Keycaps ?? [];
    public string ComposerCaptureShortcutRecorderName => TimelineWorkText.Format(
        "录制区域截图快捷键，当前为 {0}", _composerCaptureShortcut?.Display ?? UiText.T("已停用"));
    public bool HasComposerCaptureShortcut => _composerCaptureShortcut is not null;
    public string ComposerCaptureShortcutStatus => _composerCaptureShortcut is { } chord && !CaptureChordAvailable(chord)
        ? UiText.T("截图快捷键与应用快捷键冲突，暂不生效。") : "";

    internal void BindComposerCaptureShortcut(Func<string, string?> read, Action<string, string> write)
    {
        _writeComposerCaptureShortcut = write;
        if (ComposerCaptureShortcut.TryParse(read(ComposerCaptureShortcutKey) ?? "off", out var saved))
            _composerCaptureShortcut = saved;
        ComposerCaptureShortcutText = _composerCaptureShortcut?.Stored ?? "off";
        PickerShortcutsChanged += RefreshCaptureShortcutPresentation;
        LanguageChanged += RefreshCaptureShortcutPresentation;
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PaletteShortcutText)) RefreshCaptureShortcutPresentation();
        };
        RefreshCaptureShortcutPresentation();
        OnPropertyChanged(nameof(CanConfigureComposerCaptureShortcut));
    }

    private bool CaptureChordAvailable(ComposerCaptureShortcut chord) =>
        ParsePaletteChord(PaletteShortcutText) != chord.Chord &&
        PickerShortcuts.Resolve(chord.Chord, pickerOpen: true, terminalFocus: false, composing: false) is null &&
        PickerShortcuts.Resolve(chord.Chord, pickerOpen: false, terminalFocus: false, composing: false) is null &&
        !KeybindingMatching.MatchesThreadPanel(chord.Chord, _alternateThreadPanelShortcut, false);

    internal bool OwnsComposerCaptureShortcutRow(SettingRowViewModel row) =>
        ReferenceEquals(row, ComposerCaptureShortcutRow);

    internal static string? ReadRecordedComposerCaptureShortcut(KeyEventArgs args)
    {
        if (!OperatingSystem.IsLinux() || args.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Shift) ||
            args.Key is Key.ImeProcessed or Key.DeadCharProcessed ||
            args.PhysicalKey == PhysicalKey.None && args.Key == Key.None ||
            (args.ConsumedModifiers.GetValueOrDefault() & KeyModifiers.Control) != 0 ||
            WorkspaceShortcutKeys.IsAltGraphText(args)) return null;
        var chord = ReadPickerShortcutEvent(args);
        return chord.Key is { Length: 1 } key && key[0] is >= '1' and <= '9' &&
            ComposerCaptureShortcut.TryParse("ctrl+shift+" + key, out var parsed) ? parsed?.Stored : null;
    }

    internal bool MatchesComposerCaptureShortcut(KeyEventArgs args) =>
        CanConfigureComposerCaptureShortcut && _composerCaptureShortcut is { } shortcut &&
        CaptureChordAvailable(shortcut) && ReadRecordedComposerCaptureShortcut(args) == shortcut.Stored &&
        !MatchesThreadPanelShortcut(args) && !MatchesUsageOpenShortcut(args) &&
        !MatchesAlternateNewConversationShortcut(args) && ResolveThreadNavigationShortcut(args) == 0;

    [RelayCommand]
    private void ApplyComposerCaptureShortcutText() => ApplyComposerCaptureShortcut(ComposerCaptureShortcutText);

    [RelayCommand]
    private void DisableComposerCaptureShortcut() => ApplyComposerCaptureShortcut("off");

    internal void ApplyComposerCaptureShortcut(string? text)
    {
        if (!CanConfigureComposerCaptureShortcut || _writeComposerCaptureShortcut is not { } write) return;
        if (!ComposerCaptureShortcut.TryParse(text, out var parsed) ||
            parsed is { } chord && !CaptureChordAvailable(chord))
        {
            ComposerCaptureShortcutRow.SetInformationalHelpIfChanged(UiText.T("请使用未分配的 Ctrl+Shift+数字（1–9），或输入 off 停用。"));
            return;
        }
        var canonical = parsed?.Stored ?? "off";
        try { write(ComposerCaptureShortcutKey, canonical); }
        catch (DbException)
        {
            ComposerCaptureShortcutRow.SetInformationalHelpIfChanged(UiText.T("无法保存快捷键；上次有效绑定仍然生效。"));
            return;
        }
        _composerCaptureShortcut = parsed;
        ComposerCaptureShortcutText = canonical;
        ComposerCaptureShortcutRow.SetInformationalHelpIfChanged(CaptureShortcutHelp);
        RefreshCaptureShortcutPresentation();
    }

    private void RefreshCaptureShortcutPresentation()
    {
        ComposerCaptureShortcutRow.Value = _composerCaptureShortcut?.Display ?? UiText.T("已停用");
        OnPropertyChanged(nameof(ComposerCaptureShortcutKeycaps));
        OnPropertyChanged(nameof(ComposerCaptureShortcutRecorderName));
        OnPropertyChanged(nameof(HasComposerCaptureShortcut));
        OnPropertyChanged(nameof(ComposerCaptureShortcutStatus));
    }
}
