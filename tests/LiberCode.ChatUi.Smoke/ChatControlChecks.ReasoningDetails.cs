using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ReasoningDetails()
    {
        const string detail = "**Compare the real results**\n\nProvider says: 思考摘要 can belong to the actual text.";
        var legacy = new TurnActivityItem("legacy-reasoning", ActivityKind.Reasoning, "思考摘要", detail, Time);
        var terminal = new ChatTurnViewModel(new ChatTurnRecord("reasoning-details", "Prompt", "Answer", "Codex", "Offline",
            "", Time, [legacy], [], Execution: new(Selection, null, null), WorkLog: new(Time, 1100, [], "Answer")));
        var log = new TurnWorkLogView { DataContext = terminal };
        var window = new Window { Width = 630, Height = 470, Content = log };
        window.Show();
        try
        {
            Pump(150);
            if (!terminal.ShowWorkDetails) Click(window, log.FindControl<Button>("TurnWorkHeader")!, 270);
            var group = log.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible && x.Classes.Contains("workGroupHeader"));
            Click(window, group, 270);
            var step = log.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible && x.Classes.Contains("workStep"));
            var activity = (TurnActivityViewModel)step.DataContext!;
            Require(activity.RowLabel == "Compare the real results", "collapsed legacy reasoning shows the real preview");
            Require(!VisibleBodies().Any(), "collapsed reasoning doesn't mount or display its body");
            Click(window, step, 270);
            Require(activity.RowLabel is "思考" or "Thought" && activity.IsExpanded, "expanded legacy reasoning uses the concise Thought label");
            Require(VisibleBodies().Single().SourceText == detail, "expanded body is exactly the visible provider-supplied Markdown");
            Require(!log.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.IsEffectivelyVisible && text.Text is "思考摘要" or "Reasoning"), "no synthetic summary subheading remains");
            Require(activity.Item.Title == "思考摘要", "view does not mutate older stored metadata");
            Click(window, step, 270);
            Require(!activity.IsExpanded && activity.RowLabel == "Compare the real results" && !VisibleBodies().Any(),
                "reclosing restores the preview and hides the provider text");

            IEnumerable<MarkdownBody> VisibleBodies() => log.GetVisualDescendants().OfType<MarkdownBody>().Where(x => x.IsEffectivelyVisible);
        }
        finally { window.Close(); }

        var running = new TurnActivityViewModel(legacy with { Lifecycle = TurnActivityLifecycle.Running }, null);
        running.ToggleExpandCommand.Execute(null);
        Require(running.RowLabel is "思考中" or "Thinking", "an explicitly running reasoning item shows Thinking");
        Console.WriteLine("Reasoning details: preview / concise state / exact body / no artificial summary header.");
    }
}
