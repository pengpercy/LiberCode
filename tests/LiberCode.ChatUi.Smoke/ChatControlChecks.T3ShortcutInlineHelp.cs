using System.Reflection;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3ShortcutInlineHelp()
    {
        const string storageKey = "keybindings:modelPicker.toggle";
        var path = Path.Combine(Path.GetTempPath(), "unused-native-shortcut-help-" + Guid.NewGuid().ToString("N"));
        var settings = new SettingsViewModel([], [], new ProviderSetup(path), new ProviderSecrets(path), []);
        var saved = new Dictionary<string, string>(StringComparer.Ordinal);
        var writes = 0;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var bind = typeof(SettingsViewModel).GetMethod("BindPickerShortcuts", hidden)!;
        var reload = typeof(SettingsViewModel).GetMethod("ReloadPickerShortcuts", hidden)!;
        var findRow = typeof(SettingsViewModel).GetMethod("FindDeviceRow", hidden)!;
        bind.Invoke(settings,
            [(Func<string, string?>)(key => saved.GetValueOrDefault(key)),
             (Action<string, string>)((key, value) => { saved[key] = value; writes++; }), null]);
        var row = (SettingRowViewModel)findRow.Invoke(settings, ["Keybindings", "打开或关闭模型选择器"])!;
        var normalHelp = row.Help;
        var notices = new List<string>();
        row.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingRowViewModel.Help)) notices.Add(row.Help);
        };

        row.Value = "not-a-modifier+m";
        Require(notices.Count == 1 && notices[0] != normalHelp && writes == 0,
            "the first invalid shortcut updates inline help without a write");
        var firstIssue = row.Help;
        row.Value = "another-invalid-modifier+m";
        saved[storageKey] = "still-invalid+m";
        reload.Invoke(settings, []);
        Require(notices.Count == 1 && row.Help == firstIssue && writes == 0,
            "equivalent warnings from editing and refresh remain one presentation");

        row.Value = "mod+shift+unsupported-test-key";
        Require(notices.Count == 2 && row.Help != firstIssue && writes == 0,
            "a different invalid reason updates help right away");
        row.Value = "f8";
        Require(notices.Count == 3 && row.Help == normalHelp && writes == 1 && saved[storageKey] == "f8",
            "the successful in-memory edit restores the ordinary help immediately");
        reload.Invoke(settings, []);
        Require(notices.Count == 3 && row.Help == normalHelp && writes == 1,
            "reloading the same valid setting does not repeat a successful presentation");
    }
}
