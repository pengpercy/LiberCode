using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ServerSettingsFavorites()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-favorite-merge-");
        try
        {
            var data = Path.Combine(fixture.FullName, "fixture.db");
            using var first = new SqliteOrchestrationEngine(data);
            using var second = new SqliteOrchestrationEngine(data);
            first.WriteModelFavorites([]);
            var thread = first.CreateThread("fixture", "Fixture", "Favorites fixture", Selection);
            ModelDescriptor[] models =
            [
                new(Selection.ModelId, "Fixture Sol", Selection.Driver, ["default"], "default"),
                new("fixture-astra", "Fixture Astra", Selection.Driver, ["default"], "default")
            ];
            ProviderInstanceInfo[] catalog = [new(Selection.InstanceId, Selection.Driver, "Offline fixture", "", true, true, models)];
            var desktopA = Desktop(first);
            var desktopB = Desktop(second);
            var a = new ModelFavorite(Selection.InstanceId, Selection.ModelId);
            var b = new ModelFavorite(Selection.InstanceId, "fixture-astra");
            ClickStar(desktopA, a.ModelId, false);
            ClickStar(desktopB, b.ModelId, false);
            Require(first.ReadModelFavorites()!.ToHashSet().SetEquals([a, b]),
                "a stale second window preserves the first window's selected favorite");
            ClickStar(desktopA, a.ModelId, true);
            Require(first.ReadModelFavorites()!.SequenceEqual([b]), "unstar only removes the exact selected model");
            ClickStar(desktopB, b.ModelId, true);
            Require(first.ReadModelFavorites()!.Count == 0 && second.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "explicit empty favorites survive from both windows without sending a turn");

            MainWindowViewModel Desktop(SqliteOrchestrationEngine store)
            {
                // Static preview intentionally disables all durable settings writes.
                // Use the real local workspace with synthetic inventory in a plain
                // host window, not the desktop startup or any provider process.
                var vm = new MainWindowViewModel(store);
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, catalog);
                vm.ActiveThread = null;
                vm.ActiveThread = thread;
                return vm;
            }

            void ClickStar(MainWindowViewModel vm, string modelId, bool wasFavorite)
            {
                var composer = new Composer { DataContext = vm };
                var window = new Window { Content = composer, Width = 970, Height = 720 };
                window.Show();
                try
                {
                    Pump(120);
                    if (!vm.IsModelPickerOpen) Click(window, composer.FindControl<Button>("ModelPickerButton")!);
                    vm.ModelSearch = modelId;
                    Pump(100);
                    var button = window.GetVisualDescendants().OfType<Button>().Single(control => control.IsEffectivelyVisible &&
                        AutomationProperties.GetName(control) is "切换收藏" or "Toggle favorite" &&
                        control.DataContext is PickerModel row && row.Model.Id == modelId && row.IsFavorite == wasFavorite);
                    Click(window, button);
                    var updated = vm.PickerModels.Single(row => row.Model.Id == modelId);
                    Require(updated.IsFavorite != wasFavorite, "the actual favorite control reflects committed state");
                }
                finally { window.Close(); }
            }
        }
        finally { fixture.Delete(recursive: true); }
        Console.WriteLine("Server settings favorites: two independent native pickers preserve concurrent SQLite edits and explicit empty lists.");
    }
}
