using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3MarkdownThreadLabel()
    {
        var engine = new InMemoryOrchestrationEngine();
        var parent = engine.CreateThread("thread-label-fixture", "Fixture", "Source", Selection);
        var target = engine.CreateThread(parent.ProjectId, "Fixture", "Known local title", Selection);
        var markdown = $"[Authored local fallback](t3-thread://v2/local/{target.ThreadId}) and " +
            "[Missing local title](t3-thread://v2/local/missing-fixture) and " +
            "[Foreign title](t3-thread://v2/offline/unknown-fixture).";
        engine.AppendTurn(parent.ThreadId, "Passive labels", markdown, Selection);
        var model = new MainWindowViewModel(engine) { ActiveThread = engine.GetThread(parent.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = model };
        var window = new Window { Width = 800, Height = 520, Content = timeline, DataContext = model };
        window.Show();
        try
        {
            Pump(230);
            var local = timeline.GetVisualDescendants().OfType<Button>().Where(button =>
                button.Name == "NativeThreadLink" && button.IsEffectivelyVisible && button.IsEnabled).ToArray();
            Require(local.Length == 1 && AutomationProperties.GetName(local[0]) == target.Title &&
                local[0].Content is TextBlock { Text: "Known local title" },
                "loaded local conversation supplies the visible and accessible title instead of the authored fallback");
            Require(timeline.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.IsEffectivelyVisible && text.Text == "Missing local title"),
                "an unresolved local destination displays its authored title without an enabled link");
            Require(model.ActiveThread?.ThreadId == parent.ThreadId && engine.GetThread(target.ThreadId)!.Turns.Count == 0,
                "passive labels do not navigate to the target or modify its history");
        }
        finally { window.Close(); }
    }
}
