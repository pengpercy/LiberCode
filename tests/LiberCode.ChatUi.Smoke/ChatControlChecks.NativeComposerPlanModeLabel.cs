using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerPlanModeLabel()
    {
        const string draft = "Keep the local draft unchanged";
        var engine = new InMemoryOrchestrationEngine();
        var created = engine.CreateThread("plan-mode-label", "Fixture", "Owned plan draft", Selection);
        engine.SetInteractionMode(created.ThreadId, InteractionMode.Plan);
        var workspace = new MainWindowViewModel(engine, staticPreview: true)
        {
            ActiveThread = engine.GetThread(created.ThreadId),
        };
        var composer = new Composer { DataContext = workspace };
        var window = new Window { Width = 625, Height = 440, Content = composer };
        window.Show();
        window.Activate();
        try
        {
            workspace.ComposerText = draft;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            Button? PlanButton() => composer.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.ToggleInteractionModeCommand));
            WaitFor(() => window.IsActive && editor.Text == draft && workspace.IsPlanMode && PlanButton() is { Bounds.Width: > 0 },
                "actual owned idle Plan control is mounted and the exact draft is visible");
            var plan = PlanButton()!;
            var label = plan.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(item =>
                item.IsEffectivelyVisible && item.Text is "计划模式" or "Plan mode" && item.Bounds.Width > 0);
            Require(label is not null,
                "native composer Plan mode label red: the visible Plan control needs a text label, not just a tooltip");
            Require(label!.TranslatePoint(default, plan) is { } origin &&
                new Rect(plan.Bounds.Size).Contains(new Rect(origin, label.Bounds.Size)),
                "the complete label fits inside the Plan control, not in a fixed-width overflow");
            var at = Center(plan, window);
            Require(window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, plan) || plan.IsVisualAncestorOf(hit)),
                "the visible Plan control owns the physical hit");
            Click(window, plan);
            WaitFor(() => !workspace.IsPlanMode && PlanButton() is null &&
                engine.GetThread(created.ThreadId)?.InteractionMode == InteractionMode.Default,
                "the physical Plan button exits to default and hides its active mode label");
            Require(editor.Text == draft && workspace.ComposerText == draft && engine.GetThread(created.ThreadId)!.Turns.Count == 0,
                "displaying or leaving the idle mode never changes or sends this draft");
        }
        finally { window.Close(); }
    }
}
