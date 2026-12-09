using System.Reflection;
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

        VerifyFrozenOrdinaryAndNamedLevels(ProviderDriverKind.Claude,
            ["low", "medium", "high", "xhigh", "max", "ultracode", "ultrathink"]);
        VerifyFrozenOrdinaryAndNamedLevels(ProviderDriverKind.Codex,
            ["low", "medium", "high", "xhigh", "max", "ultra"]);
    }

    // Frozen EffortGlyph.test.ts:21 uses two catalogs where special modes
    // must not enlarge the ordinary four-level xhigh scale.
    private static void VerifyFrozenOrdinaryAndNamedLevels(ProviderDriverKind driver, string[] levels)
    {
        var selection = new ModelSelection("fixture-scale", driver, "fixture-model", "xhigh");
        var model = new ModelDescriptor(selection.ModelId, "Fixture model", driver, levels, "xhigh",
            EffortOptions: levels.Select(level => new ModelEffortOption(level,
                char.ToUpperInvariant(level[0]) + level[1..])).ToArray());
        ProviderInstanceInfo[] catalog = [new(selection.InstanceId, driver, "Fixture", "", true, true, [model])];
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-scale", "Fixture", "Frozen effort scale", selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true);
        typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, catalog);
        workspace.ActiveThread = thread;
        workspace.SelectedProvider = catalog[0];
        workspace.SelectedModel = model;
        workspace.SelectedEffort = selection.Effort;
        workspace.IsModelPickerOpen = true;

        var picker = new ProviderModelPicker { DataContext = workspace };
        var window = new Window { Width = 780, Height = 600, Content = picker };
        window.Show();
        try
        {
            Pump(180);
            var bars = picker.FindControl<ItemsControl>("ReasoningBars")!;
            var drawn = bars.GetVisualDescendants().OfType<Border>()
                .Where(bar => bar.IsEffectivelyVisible && bar.Width == 2).ToArray();
            Require(drawn.Select(bar => bar.Height).SequenceEqual([6d, 8d, 10d, 12d]) &&
                drawn.All(bar => bar.Opacity == 1) &&
                workspace.PickerEfforts.Single(row => row.IsSelected).DisplayLabel == "Xhigh",
                $"{driver} xhigh bars: {string.Join(",", drawn.Select(bar => $"{bar.Height}/{bar.Opacity}"))}; selection {workspace.SelectedEffort}");

            // Retarget presentation only: no model picker selection action, provider request, or send.
            var refresh = typeof(MainWindowViewModel).GetMethod("RefreshPickerReasoningBars",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            workspace.SelectedEffort = "max";
            refresh.Invoke(workspace, []);
            Pump(80);
            Require(workspace.PickerEfforts.Single(row => row.Value == "max").DisplayLabel == "Max" &&
                !bars.IsEffectivelyVisible, "max remains a named option outside the native bar scale");
            workspace.SelectedEffort = "unreported-fixture";
            refresh.Invoke(workspace, []);
            Pump(80);
            Require(!bars.IsEffectivelyVisible &&
                engine.GetThread(thread.ThreadId) is { Turns.Count: 0 } original && original.Selection == selection,
                "an unknown level has no glyph and purely visual changes do not persist or send");
        }
        finally { window.Close(); }
    }
}
