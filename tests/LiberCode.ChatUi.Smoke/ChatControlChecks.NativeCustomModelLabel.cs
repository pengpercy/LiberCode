using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCustomModelLabel()
    {
        // customModelEditor.logic.test.ts:17, display name only. No provider is detected or started.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string id = "my-model";
        const string label = "My Model";
        var choice = Selection with { InstanceId = "fixture-local", ModelId = id, Effort = "" };
        var configured = new ProviderConfiguration(CustomModels: "  my-model , catalog-id");
        var primary = new ProviderInstanceInfo(choice.InstanceId, choice.Driver, "Local fixture", "", true, true, [], configured);
        var custom = ProviderSetup.ConfiguredModels(primary).Single(model => model.Id == id);
        var catalog = new ModelDescriptor("catalog-id", "Catalog original", choice.Driver, ["low", "high"], "high");
        primary = primary with { Models = [custom, catalog] };
        var sibling = primary with { InstanceId = choice.InstanceId + "-other" };
        var root = Directory.CreateTempSubdirectory("lc-local-display-name-");
        try
        {
            var database = Path.Combine(root.FullName, "local.db");
            using var seed = new SqliteOrchestrationEngine(database);
            var thread = seed.CreateThread("fixture", "Fixture", "Offline", choice);
            seed.WriteComposerDraft(thread.ThreadId, "Keep my draft");
            Visit("", "  My Model  ", label);
            Visit(label, null, label);
            Visit(label, "", id);
            Visit("", null, id);

            void Visit(string saved, string? replacement, string expected)
            {
                using var store = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                var vm = new MainWindowViewModel(store);
                var settings = vm.Settings;
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!
                    .SetValue(vm, new[] { primary, sibling });
                vm.ActiveThread = null;
                vm.ActiveThread = store.GetThread(thread.ThreadId);
                // Populate the existing provider settings overlay from inert in-memory inventory.
                typeof(SettingsViewModel).GetProperty("SelectedProvider")!.SetValue(settings, new SettingsProvider(primary, ProviderHealth.Ready));
                typeof(SettingsViewModel).GetProperty("IsProviderInstanceOpen")!.SetValue(settings, true);
                typeof(SettingsViewModel).GetMethod("RefreshProviderModelOrder", hidden)!.Invoke(settings, null);
                var window = new SettingsWindow { DataContext = settings, Width = 1100, Height = 900 };
                window.Show();
                try
                {
                    Pump(150);
                    var overlay = window.FindControl<Grid>("ProviderInstanceOverlay")!;
                    overlay.GetVisualDescendants().OfType<Expander>().Single().IsExpanded = true;
                    Pump(180);
                    var row = settings.ProviderModelOrderRows.Single(r => r.ModelId == id);
                    Require(overlay.IsEffectivelyVisible && settings.ProviderModelOrderRows.Count == 2 &&
                        overlay.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                            ReferenceEquals(text.DataContext, row) && text.Text == id) && vm.SelectedModel?.Id == id,
                        "the saved custom model ID is visible in the real local model order list");
                    var editors = overlay.GetVisualDescendants().OfType<TextBox>().Where(box =>
                        box.IsEffectivelyVisible && box.Name == "CustomModelDisplayName").ToArray();
                    Require(editors.Length == 1 && ReferenceEquals(editors[0].DataContext, row),
                        $"Local custom model display name: visible editors={editors.Length}.");
                    var editor = editors.Single();
                    Require((editor.Text ?? "") == saved, "only the exact custom ID has its saved name; the catalog label stays untouched");
                    if (replacement is not null)
                    {
                        editor.BringIntoView();
                        Pump(120);
                        Require(editor.Focus(), "display name field takes keyboard focus");
                        editor.SelectAll();
                        if (replacement.Length > 0) window.KeyTextInput(replacement);
                        else
                        {
                            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                            window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                        }
                        Pump(90);
                        Require((editor.Text ?? "") == replacement, "typing or clearing only changes the label draft");
                        var save = overlay.GetVisualDescendants().OfType<Button>().Single(button =>
                            button.Name == "SaveCustomModelDisplayName" && ReferenceEquals(button.DataContext, row));
                        save.BringIntoView();
                        Pump(120);
                        Click(window, save);
                        WaitFor(() => vm.ActiveModelTriggerLabel == expected, "saved name appears in the existing composer trigger");
                    }
                }
                finally { window.Close(); }

                // Mount the native picker directly: opening the provider popover would schedule detection.
                var picker = new ProviderModelPicker { DataContext = vm };
                var host = new Window { Width = 780, Height = 600, Content = picker };
                host.Show();
                try
                {
                    vm.ModelSearch = id;
                    WaitFor(() => Shows(primary, expected) && Shows(sibling, id),
                        "the picker keeps both instance IDs separate, including after a fresh SQLite open");
                    vm.ModelSearch = expected;
                    WaitFor(() => Shows(primary, expected), "search also finds the saved display name");
                    vm.ModelSearch = catalog.Id;
                    WaitFor(() => Shows(primary, catalog.Label, catalog.Id), "a real catalog name wins over a matching configured ID");
                    Require(vm.ActiveModelTriggerLabel == expected && vm.SelectedProvider?.InstanceId == choice.InstanceId &&
                        vm.SelectedModel == custom && custom.Label == id && custom.EffortLevels.Count == 0 && custom.DefaultEffort == "" &&
                        catalog.EffortLevels.SequenceEqual(["low", "high"]) && catalog.DefaultEffort == "high" &&
                        store.GetThread(thread.ThreadId) is { Turns.Count: 0 } unchanged && unchanged.Selection == choice &&
                        store.ReadComposerDraft(thread.ThreadId) == "Keep my draft" && store.ReadComposerQueue().Count == 0,
                        "names never change a model ID, supported reasoning options, defaults, draft or sent history");
                    bool Shows(ProviderInstanceInfo instance, string text, string modelId = id) =>
                        picker.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible &&
                            block.Text == text && block.DataContext is PickerModel item &&
                            item.Provider.InstanceId == instance.InstanceId && item.Model.Id == modelId);
                }
                finally
                {
                    host.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
