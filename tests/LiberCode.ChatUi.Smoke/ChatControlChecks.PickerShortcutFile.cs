using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void PickerShortcutFileImport()
    {
        T3NativeCommandPaletteRanking();
        const string one = "keybindings:modelPicker.jump.1";
        const string two = "keybindings:modelPicker.jump.2";
        const string profile =
            """[{"command":"modelPicker.jump.1","key":"mod+2"},{"command":"modelPicker.jump.2","key":"mod+1"}]""";
        var dir = Directory.CreateTempSubdirectory("libercode-picker-file-");
        try
        {
            var path = Path.Combine(dir.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(path);
            using var external = new SqliteOrchestrationEngine(path);
            store.WriteSetting(one, "");
            var workspace = new MainWindowViewModel(store);
            workspace.Settings.OpenPage("Keybindings");
            var window = new SettingsWindow { DataContext = workspace.Settings, Width = 920, Height = 800 };
            var profilePath = Path.Combine(dir.FullName, "shortcuts.json");
            File.WriteAllText(profilePath, profile);
            Func<Task<string?>> select = () => Task.FromResult<string?>(profilePath);
            typeof(SettingsWindow).GetProperty("SelectPickerShortcutPathOverride", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(window, select);
            window.Show();
            try
            {
                Pump(220);
                Button ButtonNamed(string name) => window.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Name == name && button.IsEffectivelyVisible);
                void Press(string name)
                {
                    Click(window, ButtonNamed(name));
                    for (var attempt = 0; workspace.Settings.PickerShortcutFileBusy && attempt < 30; attempt++) Pump(20);
                    Require(!workspace.Settings.PickerShortcutFileBusy, "file import reads finish without blocking Settings");
                }
                Press("PickerShortcutImportBrowse");
                Require(workspace.Settings.HasPickerShortcutFilePreview && workspace.Settings.PickerShortcutFileChanges.Count == 2 &&
                    store.ReadSetting(one) == "" && store.ReadSetting(two) is null, "visible file preview makes no SQLite changes");
                Press("PickerShortcutImportCancel");
                Require(!workspace.Settings.HasPickerShortcutFilePreview && store.ReadSetting(two) is null,
                    "cancel discards the uncommitted preview");

                Press("PickerShortcutImportBrowse");
                Press("PickerShortcutImportApply");
                var combo = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
                var resolve = typeof(SettingsViewModel).GetMethod("ResolvePickerShortcut", BindingFlags.NonPublic | BindingFlags.Instance)!;
                string? Resolve() => (string?)resolve.Invoke(workspace.Settings,
                    [new KeyEventArgs { Key = Key.D2, PhysicalKey = PhysicalKey.Digit2, KeySymbol = "2", KeyModifiers = combo }, true, false, false]);
                Require(external.ReadSetting(one) == "mod+2" && external.ReadSetting(two) == "mod+1" &&
                    Resolve() == "modelPicker.jump.1", "confirm atomically swaps and updates active keyboard dispatch");
                Press("PickerShortcutImportUndo");
                Require(external.ReadSetting(one) == "" && external.ReadSetting(two) is null && Resolve() == "modelPicker.jump.2",
                    "undo restores independent raw SQLite rows and active dispatch");

                var explicitDefault = OperatingSystem.IsMacOS() ? "command+1" : "control+1";
                File.WriteAllText(profilePath, $$"""[{"command":"modelPicker.jump.1","key":"{{explicitDefault}}"}]""");
                Press("PickerShortcutImportBrowse");
                Require(!workspace.Settings.HasPickerShortcutFilePreview && external.ReadSetting(one) == "",
                    "loading a differently spelled default is an effective no-op and keeps the original row");
                File.WriteAllText(profilePath, """[{"command":"modelPicker.jump.1","key":"off"}]""");
                Press("PickerShortcutImportBrowse");
                Press("PickerShortcutImportApply");
                Require(external.ReadSetting(one) == "off", "explicit disable stays a real override");
                File.WriteAllText(profilePath, $$"""[{"command":"modelPicker.jump.1","key":"{{explicitDefault}}"}]""");
                Press("PickerShortcutImportBrowse");
                Require(workspace.Settings.PickerShortcutFileChanges.Single().After == "mod+1" && external.ReadSetting(one) == "off",
                    "reset preview shows the actual default before changing storage");
                Press("PickerShortcutImportApply");
                Require(external.ReadSetting(one) is null, "confirming reset leaves only the inherited default and no override row");
                Press("PickerShortcutImportUndo");
                Require(external.ReadSetting(one) == "off", "undo recovers the original disabled override exactly");

                File.WriteAllText(profilePath, profile);
                Press("PickerShortcutImportBrowse");
                external.WriteSetting(one, "f8");
                Press("PickerShortcutImportApply");
                Require(external.ReadSetting(one) == "f8" && external.ReadSetting(two) is null &&
                    (workspace.Settings.PickerShortcutFileStatus.Contains("本次操作未保存", StringComparison.Ordinal) ||
                     workspace.Settings.PickerShortcutFileStatus.Contains("not saved", StringComparison.Ordinal)),
                    "confirm refuses a stale preview without reverting another writer");
                File.WriteAllBytes(profilePath, new byte[8 * 1024 + 1]);
                Press("PickerShortcutImportBrowse");
                Require(!workspace.Settings.HasPickerShortcutFilePreview &&
                    workspace.Settings.PickerShortcutFileStatus.Contains("8 KB", StringComparison.Ordinal) &&
                    external.ReadSetting(one) == "f8", "oversize file cannot become an actionable import");
            }
            finally { window.Close(); }
        }
        finally { dir.Delete(recursive: true); }
        Console.WriteLine("Picker settings: bounded import, confirmation, active key swap, atomic undo and stale refusal.");
        SettingsAndPaletteAcceptance();
    }
}
