using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3PiThinkingLabels()
    {
        var engine = new InMemoryOrchestrationEngine();
        string[] levels = ["low", "high", "max"];
        ModelEffortOption[] choices = [new("low", "Low"), new("high", "High"), new("max", "Max")];
        var pi = ProviderDriverKind.Pi;
        var generic = ProviderDriverKind.Codex;
        var rows = new (ProviderDriverKind Driver, string Current, string Default, string Expected, string Effective)[]
        {
            (pi, "", "", "Thinking", ""),
            (pi, "", "high", "High", "high"),
            (pi, "low", "", "Low", "low"),
            (pi, "max", "high", "Max", "max"),
            (generic, "", "", "", "")
        };
        var models = rows.Select((row, index) =>
            new ModelDescriptor($"fixture-{index}", "Offline reasoning fixture", row.Driver, levels, row.Default, EffortOptions: choices)).ToArray();
        var threads = rows.Select((row, index) =>
            engine.CreateThread("fixture-pi-thinking", "Fixture", $"Pi thinking fixture {index}",
                new(row.Driver == pi ? "fixture-pi" : "fixture-generic", row.Driver, models[index].Id, row.Current))).ToArray();
        ProviderInstanceInfo[] catalog =
        [
            new("fixture-pi", pi, "Pi", "", true, true, models.Where(model => model.Driver == pi).ToArray()),
            new("fixture-generic", generic, "Codex", "", true, true, models.Where(model => model.Driver == generic).ToArray())
        ];
        var workspace = new MainWindowViewModel(engine, staticPreview: true);
        typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, catalog);
        workspace.ActiveThread = null;
        workspace.ActiveThread = threads[0];
        var composer = new Composer { DataContext = workspace };
        var window = new Window { Width = 1000, Height = 600, Content = composer };
        window.Show();
        try
        {
            for (var index = 0; index < rows.Length; index++)
            {
                var row = rows[index];
                workspace.ActiveThread = threads[index];
                Pump(100);
                var trigger = composer.FindControl<Button>("ModelPickerButton")!;
                var label = trigger.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("modelTriggerLabel"));
                var expected = models[index].Label + (row.Expected.Length == 0 ? "" : " · " + row.Expected);
                Require(label.IsEffectivelyVisible && label.Text == expected && workspace.SelectedEffort == row.Effective,
                    "the native trigger distinguishes reported/default reasoning from an absent choice");
                Require(engine.GetThread(threads[index].ThreadId) is { Turns.Count: 0 } stored &&
                    stored.Selection.ModelId == models[index].Id && stored.Selection.Effort == row.Current,
                    "rendering alone never invents a saved selection or starts a turn");
            }
        }
        finally { window.Close(); }
    }
}
