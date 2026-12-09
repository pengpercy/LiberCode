using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3PickerReasoningBars()
    {
        var driver = ProviderDriverKind.AcpRegistry;
        var selection = new ModelSelection("fixture-reasoning", driver, "fusion", "medium");
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("effort-fixture", "Fixture", "Reasoning display", selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true);
        ProviderInstanceInfo[] catalog =
        [
            new(selection.InstanceId, driver, "Offline fixture", "", true, true,
                [new(selection.ModelId, "Fusion", driver, ["low", "medium", "high"], "medium",
                    ServiceTiers: [new("plan", "Plan"), new("standard", "Standard"), new("fast", "Fast")],
                    EffortOptions: [new("low", "Low"), new("medium", "Medium"), new("high", "High")],
                    DefaultServiceTier: "standard")])
        ];
        typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, catalog);
        workspace.ActiveThread = null;
        workspace.ActiveThread = thread;
        workspace.IsModelPickerOpen = true;
        var picker = new ProviderModelPicker { DataContext = workspace };
        var window = new Window { Width = 780, Height = 600, Content = picker };
        window.Show();
        try
        {
            Pump(140);
            Verify("medium", [1, 1, 0.4]);
            var high = picker.FindControl<ItemsControl>("EffortRows")!.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && button.DataContext is PickerEffort { Value: "high" });
            Click(window, high, 120);
            Verify("high", [1, 1, 1]);
            Require(engine.GetThread(thread.ThreadId) is { Turns.Count: 0 } updated && updated.Selection.Effort == "high" &&
                updated.Selection.ModelId == selection.ModelId && (updated.Selection.ServiceTier ?? "standard") == "standard",
                "actual picker selection is retained in-memory without changing the model, speed, or submitting a turn");
        }
        finally { window.Close(); }

        void Verify(string effort, double[] opacities)
        {
            var rows = picker.FindControl<ItemsControl>("EffortRows")!.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible).Select(button => (PickerEffort)button.DataContext!).ToArray();
            Require(rows.Select(row => row.DisplayLabel).SequenceEqual(["Low", "Medium", "High"]) &&
                rows.Single(row => row.IsSelected).Value == effort,
                "reasoning lists only the three catalog levels in order, not the similarly named nonreasoning choices");
            var bars = picker.FindControl<ItemsControl>("ReasoningBars")!;
            var drawnBars = bars.GetVisualDescendants().OfType<Border>()
                .Where(bar => bar.IsEffectivelyVisible && bar.Width == 2).ToArray();
            Require(drawnBars.Select(bar => bar.Height).SequenceEqual([6d, 9d, 12d]) &&
                drawnBars.Select(bar => bar.Opacity).SequenceEqual(opacities),
                "the actual picker draws increasing bars and fills them according to the selected level");
        }
    }
}
