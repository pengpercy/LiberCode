using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Views;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Providers;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProviderModelVisibility()
    {
        var root = Directory.CreateTempSubdirectory("libercode-model-visibility-");
        try
        {
            const string fallback = "fixture-visible";
            var database = Path.Combine(root.FullName, "desktop.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            var primary = Selection with { Effort = "high" };
            var sibling = primary with { InstanceId = primary.InstanceId + "-sibling" };
            var first = store.CreateThread("fixture", "Fixture", "Preferred model", primary);
            var second = store.CreateThread("fixture", "Fixture", "Independent instance", sibling);
            ProviderInstanceInfo[] providers = [
                Fixture(primary) with { Models = [
                    new(primary.ModelId, "Preferred model", primary.Driver, ["default", "high"], "default"),
                    new(fallback, "Visible alternate", primary.Driver, ["default"], "default")
                ] },
                Fixture(sibling)
            ];
            var workspace = Open(store, first.ThreadId);
            Edit(workspace);
            var model = workspace.Settings.ProviderModelOrderRows.Single(row => row.ModelId == primary.ModelId);
            Require(workspace.SelectedModel?.Id == primary.ModelId && workspace.SelectedEffort == "high",
                "the original same-instance preference is installed and selectable");
            Toggle(workspace, model);
            Require(workspace.SelectedProvider?.InstanceId == primary.InstanceId && workspace.SelectedModel?.Id == fallback &&
                workspace.SelectedEffort == "default", "explicit hiding picks the next visible model on that same instance");
            workspace.ModelSearch = primary.ModelId;
            Require(workspace.PickerModels.All(row => row.Provider.InstanceId != primary.InstanceId || row.Model.Id != primary.ModelId),
                "a hidden model does not appear in search on its own instance");
            workspace.ActiveThread = store.GetThread(second.ThreadId);
            Require(workspace.SelectedModel?.Id == primary.ModelId && workspace.SelectedProvider?.InstanceId == sibling.InstanceId,
                "the identically named model remains selected on a sibling instance");
            Require(store.GetThread(first.ThreadId)?.Selection == primary && store.GetThread(first.ThreadId)?.Turns.Count == 0,
                "changing a local visibility preference neither rewrites the stored thread choice nor sends");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var fresh = Open(reopened, first.ThreadId);
            Require(fresh.SelectedProvider?.InstanceId == primary.InstanceId && fresh.SelectedModel?.Id == fallback,
                "the same-instance visibility preference survives reopening the SQLite workspace");
            Edit(fresh);
            Toggle(fresh, fresh.Settings.ProviderModelOrderRows.Single(row => row.ModelId == fallback));
            Require(fresh.SelectedModel is null,
                "hiding every model does not silently cross to a different provider instance");
            Edit(fresh);
            Toggle(fresh, fresh.Settings.ProviderModelOrderRows.Single(row => row.ModelId == primary.ModelId));
            Require(fresh.SelectedModel?.Id == primary.ModelId && fresh.SelectedEffort == "high",
                "restoring visibility restores the original saved preference and its effort");
            Edit(fresh);
            Toggle(fresh, fresh.Settings.ProviderModelOrderRows.Single(row => row.ModelId == fallback));
            // The local visibility preference changes the chooser, never the
            // already-running turn's selected native model/session.
            fresh.ActiveThread = reopened.GetThread(first.ThreadId)! with { Status = ThreadStatus.Running };
            Require(fresh.IsActiveThreadRunning && fresh.SelectedModel?.Id == primary.ModelId,
                "the inert running record starts with the original model");
            Edit(fresh);
            Toggle(fresh, fresh.Settings.ProviderModelOrderRows.Single(row => row.ModelId == primary.ModelId));
            Require(fresh.IsActiveThreadRunning && fresh.SelectedModel?.Id == primary.ModelId &&
                reopened.GetThread(first.ThreadId)?.Selection == primary, "hiding a model does not switch the running turn");
            fresh.ActiveThread = null;
            fresh.ActiveThread = reopened.GetThread(first.ThreadId);
            Require(fresh.SelectedModel?.Id == fallback,
                "the next idle visit adopts the available model from the same instance");
            Console.WriteLine("Native provider model visibility: instance-scoped settings, fallback, reopen, and restore.");

            ProviderInstanceInfo Fixture(ModelSelection selection) => new(selection.InstanceId, selection.Driver,
                "Offline fixture", "", true, true, [new(selection.ModelId, "Preferred model", selection.Driver, ["default", "high"], "default")]);

            MainWindowViewModel Open(SqliteOrchestrationEngine engine, string threadId)
            {
                var vm = new MainWindowViewModel(engine);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm.Settings, null);
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, providers);
                vm.ActiveThread = null;
                vm.ActiveThread = engine.GetThread(threadId);
                return vm;
            }

            void Edit(MainWindowViewModel vm)
            {
                // Populate the exact model-settings page without triggering executable detection.
                typeof(SettingsViewModel).GetProperty("SelectedProvider")!.SetValue(vm.Settings, new SettingsProvider(providers[0], ProviderHealth.Ready));
                typeof(SettingsViewModel).GetProperty("IsProviderInstanceOpen")!.SetValue(vm.Settings, true);
                typeof(SettingsViewModel).GetMethod("RefreshProviderModelOrder", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm.Settings, null);
            }

            static void Toggle(MainWindowViewModel vm, ModelOrderSettingRow row)
            {
                var window = new SettingsWindow { DataContext = vm.Settings, Width = 1100, Height = 900 };
                window.Show();
                try
                {
                    Pump(150);
                    var overlay = window.FindControl<Grid>("ProviderInstanceOverlay")!;
                    Require(overlay.IsEffectivelyVisible, "the native provider settings are visible");
                    overlay.GetVisualDescendants().OfType<Expander>().Single().IsExpanded = true;
                    Pump(150);
                    var button = overlay.GetVisualDescendants().OfType<Button>().SingleOrDefault(control =>
                        control.IsEffectivelyVisible && ReferenceEquals(control.DataContext, row) &&
                        control.Content is string && control.CommandParameter is ModelOrderSettingRow &&
                        control.Content is not "↑" and not "↓");
                    Require(button is not null && button.Command is not null,
                        "the native instance settings provide a model visibility action");
                    button!.BringIntoView();
                    Pump(80);
                    Click(window, button!);
                    Pump(100);
                }
                finally { window.Close(); }
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
