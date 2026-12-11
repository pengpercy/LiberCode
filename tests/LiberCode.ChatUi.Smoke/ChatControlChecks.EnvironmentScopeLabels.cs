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

        foreach (var outcome in new[] { false, true })
        {
            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var checkedHost = "";
            Func<string, CancellationToken, Task<bool>> check = (host, _) =>
            {
                checkedHost = host;
                return pending.Task; // Simulate a response that ignores cancellation.
            };
            typeof(SettingsViewModel).GetField("_checkSshForEnrollment", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.SetValue(settings, check);
            settings.OpenAddEnvironmentCommand.Execute(null);
            settings.EnvironmentConnection = "first-unregistered.invalid";
            var before = settings.ProviderDevices.ToArray();
            var running = settings.ContinueAddEnvironmentCommand.ExecuteAsync(null);
            Require(checkedHost == "first-unregistered.invalid", "the form checks only the submitted host");
            settings.EnvironmentConnection = "second-unregistered.invalid";
            pending.SetResult(outcome);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!running.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(3)) Pump(10);
            Require(running.IsCompletedSuccessfully, "the obsolete verification settles");
            Require(settings.IsAddEnvironmentOpen && settings.EnvironmentFeedback.Length == 0 &&
                settings.ProviderDevices.SequenceEqual(before),
                "an obsolete SSH result cannot repaint, save or close the edited environment form");
            settings.CloseOverlaysCommand.Execute(null);
        }
    }
}
