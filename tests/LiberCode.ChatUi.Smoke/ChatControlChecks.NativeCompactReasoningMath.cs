using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 MessagesTimeline.browser.test.tsx:1804. Only synthetic public summary text.
    internal static void NativeCompactReasoningMath()
    {
        const string source = "## Reasoning\n\nUse **norm** $|x|$ and \\[x^2\\]";
        const string label = "Reasoning Use norm |x| and x^2";
        var item = new TurnActivityItem("public-summary", ActivityKind.Reasoning, "Thought", source, Time);
        var history = new ChatTurnViewModel(new ChatTurnRecord("summary", "Prompt", "Answer", "Fixture", "Offline",
            "", Time, [item], [], Execution: new(Selection, null, null), WorkLog: new(Time, 1100, [], "Answer")));
        var log = new TurnWorkLogView { DataContext = history };
        var window = new Window { Width = 700, Height = 480, Content = log };
        window.Show();
        try
        {
            Pump(150);
            if (!history.ShowWorkDetails) Click(window, log.FindControl<Button>("TurnWorkHeader")!, 270);
            Click(window, VisibleButton("workGroupHeader"), 270);
            var step = VisibleButton("workStep");
            Require(AutomationProperties.GetName(step) == label && HasFormulaRuns(step),
                "the collapsed summary renders exactly the two inline formulas between its flattened text runs");
            Require(!Bodies().Any(), "the summary does not mount the expanded body");
            Click(window, step, 270);
            Require(AutomationProperties.GetName(step) is "思考" or "Thought" &&
                    !Runs(step).Any(run => run.FontStyle == FontStyle.Italic) && Bodies().Single().SourceText == source,
                "opening replaces the preview with the normal status and shows the unmodified body");
            Click(window, step, 270);
            Require(HasFormulaRuns(step) && !Bodies().Any() && ((TurnActivityViewModel)step.DataContext!).Item.Detail == source,
                "folding restores the typed preview without changing the original");
        }
        finally { window.Close(); }

        var live = new ChatTurnViewModel(new("live-summary", "Prompt", "", "Fixture", "Offline",
            "", Time, [], [], Execution: new(Selection, null, null))) { IsLive = true };
        log = new TurnWorkLogView { DataContext = live };
        window = new Window { Width = 700, Height = 480, Content = log };
        window.Show();
        try
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(ChatTurnViewModel).GetMethod("ConfigureLiveActivity", flags)!.Invoke(live, ["Fixture"]);
            typeof(ChatTurnViewModel).GetMethod("ObserveLiveProviderOutput", flags)!.Invoke(live, ["正在思考…"]);
            var set = typeof(ChatTurnViewModel).GetMethod("SetLiveActivities", flags)!;
            Update(source);
            var header = VisibleButton("workGroupHeader");
            Require(AutomationProperties.GetName(header) == label && HasFormulaRuns(header),
                "the current live summary exposes the same typed formulas");
            Update(label);
            Require(ReferenceEquals(header, VisibleButton("workGroupHeader")) && Plain(header, label),
                "the reused live header clears obsolete formulas even when the accessible string is unchanged");
            Update(source);
            Require(HasFormulaRuns(header), "the same header restores formulas after a plaintext update");
            Update("Keep \u0060$x$\u0060 literal and pay $5-$10");
            Require(Plain(header, "Keep $x$ literal and pay $5-$10"), "code and prices remain literal after a live update");

            void Update(string summary)
            {
                set.Invoke(live, [new[] { item with { Detail = summary, Lifecycle = TurnActivityLifecycle.Running } }]);
                Pump(100);
            }
        }
        finally { window.Close(); }

        Button VisibleButton(string kind) => log.GetVisualDescendants().OfType<Button>()
            .Single(b => b.IsEffectivelyVisible && b.Classes.Contains(kind) && b.Bounds.Height > 0);
        IEnumerable<MarkdownBody> Bodies() => log.GetVisualDescendants().OfType<MarkdownBody>().Where(b => b.IsEffectivelyVisible);
        static IEnumerable<TextBlock> Labels(Button button) => button.GetVisualDescendants().OfType<TextBlock>()
            .Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0 && !b.Classes.Contains("workTime"));
        static IEnumerable<Run> Runs(Button button) => Labels(button).SelectMany(b => b.Inlines?.OfType<Run>() ?? Enumerable.Empty<Run>());
        static bool Plain(Button button, string value) => AutomationProperties.GetName(button) == value &&
            Labels(button).Any(b => b.Text == value) && !Runs(button).Any();
        static bool HasFormulaRuns(Button button) => Runs(button).Select(run =>
                (Text: run.Text ?? "", Math: run.FontStyle == FontStyle.Italic, Name: AutomationProperties.GetName(run) ?? ""))
            .SequenceEqual(new[] { ("Reasoning Use norm ", false, ""), ("|x|", true, "|x|"),
                (" and ", false, ""), ("x^2", true, "x^2") });
    }
}
