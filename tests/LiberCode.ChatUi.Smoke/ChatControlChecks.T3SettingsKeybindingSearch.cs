using System.Reflection;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3SettingsKeybindingSearch()
    {
        var unused = Path.Combine(Path.GetTempPath(), "unused-keybinding-search-" + Guid.NewGuid().ToString("N"));
        var settings = new SettingsViewModel([], [], new ProviderSetup(unused), new ProviderSecrets(unused), []);
        var writeCalls = 0;
        var bind = typeof(SettingsViewModel).GetMethod("BindPickerShortcuts", BindingFlags.Instance | BindingFlags.NonPublic)!;
        bind.Invoke(settings,
            [(Func<string, string?>)(name => name == "keybindings:composer.effort" ? "mod+shift+j" : null),
             (Action<string, string>)((_, _) => writeCalls++), null]);
        settings.OpenPage("Keybindings");
        var rows = settings.SelectedPage!.Cards.SelectMany(card => card.Rows).ToArray();
        var configured = rows.Single(row => row.Value == "mod+shift+j");
        var searchAction = rows.Single(row => row.Name == "搜索会话");

        settings.Search = OperatingSystem.IsMacOS() ? "cmd+shift+j" : "Ctrl+Shift+J";
        Require(settings.VisibleGroups.SelectMany(group => group.Pages).Any(page => page.IsKeybindingsSection) &&
                rows.Where(row => row.IsSearchMatch).SequenceEqual([configured]),
            "the platform alias finds the exact synthetic shortcut row in Settings");
        settings.Search = "MOD+SHIFT+J";
        Require(rows.Where(row => row.IsSearchMatch).SequenceEqual([configured]),
            "the literal value shown by the field matches case-insensitively");
        settings.Search = OperatingSystem.IsMacOS() ? "⌘K" : "ctrl+k";
        Require(rows.Where(row => row.IsSearchMatch).SequenceEqual([searchAction]) &&
                configured.Value == "mod+shift+j" && writeCalls == 0,
            "read-only command labels remain searchable and none of the searches changes a binding");
    }
}
