using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ProviderSettingsForm.test.ts:55 — use an absent absolute executable so
    // opening the form cannot discover an installed Claude or a real user account.
    internal static void NativeClaudeAutoCompactWindow()
    {
        var root = Directory.CreateTempSubdirectory("libercode-compact-setting-");
        try
        {
            const string key = "providers.configured";
            var path = Path.Combine(root.FullName, "settings.db");
            using var store = new SqliteOrchestrationEngine(path);
            var source = new ProviderInstanceInfo("test-claude", ProviderDriverKind.Claude, "Fixture", "", false, false, [],
                new(BinaryPath: Path.Combine(root.FullName, "nonexistent"), LaunchArguments: "--x"));
            var schema = LiberCodeJsonContext.Default.ListProviderInstanceInfo;
            var original = JsonSerializer.Serialize([source], schema);
            store.WriteSetting(key, original);
            var settings = new SettingsViewModel([source], [], new ProviderSetup(root.FullName),
                new ProviderSecrets(Path.Combine(root.FullName, "credentials")), []);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(settings, null);
            // Populate the normally closed scheduler overlay without starting any worker.
            typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(settings,
                new ScheduledTasksPageViewModel(() => throw new InvalidOperationException(), () => [], () => [], _ => [],
                    _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), _ => false));
            var writes = 0;
            settings.ProviderConfigurationChanged += providers =>
            {
                store.WriteSetting(key, JsonSerializer.Serialize(providers.ToList(), schema));
                writes++;
            };
            settings.OpenPage("Providers");
            var window = new SettingsWindow { DataContext = settings, Width = 1100, Height = 890 };
            try
            {
                window.Show();
                window.Activate();
                Pump(120);
                var overlay = window.FindControl<Grid>("ProviderInstanceOverlay")!;
                void Open(ProviderInstanceInfo provider)
                {
                    settings.OpenProviderInstanceCommand.Execute(new SettingsProvider(provider));
                    WaitFor(() => overlay.IsEffectivelyVisible && !settings.IsDetectingProvider, "offline instance editor opens");
                    overlay.GetVisualDescendants().OfType<Expander>().Single().IsExpanded = true;
                    Pump(140);
                }

                Open(source);
                var field = window.FindControl<TextBox>("ClaudeAutoCompactWindowField");
                Require(field is { IsEffectivelyVisible: true } && string.IsNullOrEmpty(field.Text),
                    "Claude has a blank per-instance auto-compact window editor");
                var save = overlay.GetVisualDescendants().OfType<Button>()
                    .Single(button => ReferenceEquals(button.Command, settings.SaveProviderInstanceCommand));
                void EditAndSave(string value)
                {
                    var input = field!;
                    input.BringIntoView();
                    Pump(80);
                    Require(input.Focus(), "auto-compact field receives focus");
                    input.SelectAll();
                    window.KeyTextInput(value);
                    Pump(60);
                    Require(input.Text == value, "the native editor received the complete draft");
                    Require(save.IsEffectivelyEnabled && window.InputHitTest(Center(save, window)) is Avalonia.Visual hit &&
                        (hit == save || save.IsVisualAncestorOf(hit)), "the real Save button owns its pointer target");
                    Click(window, save);
                }

                foreach (var invalid in new[] { "300k", "50000" })
                {
                    EditAndSave(invalid);
                    Require(settings.IsProviderInstanceOpen && settings.HasProviderFeedback && writes == 0 &&
                        store.ReadSetting(key) == original && settings.ProviderArguments == "--x",
                        $"invalid window keeps the editor open and arguments intact: open={settings.IsProviderInstanceOpen}, " +
                        $"feedback={settings.HasProviderFeedback}, writes={writes}, unchanged={store.ReadSetting(key) == original}, " +
                        $"arguments preserved={settings.ProviderArguments == "--x"}");
                }
                EditAndSave("300000");
                Require(writes == 1 && !settings.IsProviderInstanceOpen, "valid window saves exactly once");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                var saved = JsonSerializer.Deserialize(reopened.ReadSetting(key)!, schema)!.Single();
                Require(saved.Configuration?.LaunchArguments == "--x", "extra arguments survive a valid edit");
                Open(saved);
                Require(field!.Text == "300000", "saved Claude window reloads from SQLite");
                EditAndSave("  ");
                Require(writes == 2 && !settings.IsProviderInstanceOpen &&
                    !reopened.ReadSetting(key)!.Contains("autoCompactWindow", StringComparison.Ordinal),
                    "clearing the field removes the override instead of writing a placeholder");
                Open(source with { InstanceId = "fixture-other", Driver = ProviderDriverKind.Codex });
                Require(!field.IsEffectivelyVisible, "the Claude preference is hidden on other providers");
            }
            finally { window.Close(); }
        }
        finally { root.Delete(recursive: true); }
    }
}
