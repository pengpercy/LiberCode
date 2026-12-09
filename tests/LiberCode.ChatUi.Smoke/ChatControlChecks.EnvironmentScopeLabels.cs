using LiberCode.Contracts;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void T3NativeEnvironmentScopeLabels()
    {
        const string scope = "SshEnvironment:";
        const string north = "a-fixture.invalid";
        const string south = "b-fixture.invalid";
        const string west = "west-fixture.invalid";
        var unused = Path.Combine(Path.GetTempPath(), "libercode-unused-env-labels-" + Guid.NewGuid().ToString("N"));
        // No MainWindow or provider startup/pairing path: this exercises only
        // the settings model's public in-memory device/scope presentation.
        var settings = new SettingsViewModel([], [], new ProviderSetup(unused), new ProviderSecrets(unused), []);
        settings.InitializeProviderDevices([
            new(west, "Zeta desk"), new(south, "alpha desk"), new(north, "Alpha desk"), new(north, "Wrong duplicate"),
        ]);
        settings.OpenPage("Threads");

        var choices = settings.ScopeMenuItems;
        Require(choices.Select(item => item.Value).SequenceEqual(["Device", scope + north, scope + south, scope + west]),
            "local scope remains first and remote display names sort case-insensitively with exact host ties");
        Require(choices[1].Label == "Alpha desk · SSH · " + north && choices[2].Label == "alpha desk · SSH · " + south,
            "matching display labels retain separate exact registrations and the registered host");
        Require(settings.ProviderDevices.Select(device => device.Host).SequenceEqual(["", west, south, north]),
            "sorting the scope presentation does not reorder or replace the underlying registration inventory");

        settings.SelectScopeCommand.Execute(scope + south);
        Require(settings.ScopePrimaryLabel == "alpha desk" && settings.ScopeSecondaryLabel == south &&
            settings.ScopeMenuItems.Single(item => item.IsSelected).Value == scope + south,
            "selecting a same-label environment uses the real exact host, not the alphabetical row position");
    }
}
