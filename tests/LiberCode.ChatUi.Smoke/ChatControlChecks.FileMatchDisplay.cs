using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3FileMatchDisplay()
    {
        // Provider output is synthetic. These path labels are never resolved or opened.
        const string interleaved = "src/one.ts:1:export const heading = \"intro\";\n" +
            "src/two.ts:4:export const second = 2;\n" +
            "src/one.ts:3:    export const footer = \"outro\";";
        const string grouped = "src/one.ts\n  1: export const heading = \"intro\";\n" +
            "  3:     export const footer = \"outro\";\n\n" +
            "src/two.ts\n  4: export const second = 2;";
        var item = new TurnActivityItem("file-search", ActivityKind.Search, "Search", "", Time,
            CommandOutput: GrepOutput.FormatForTimeline(interleaved, null),
            Lifecycle: TurnActivityLifecycle.Completed);
        var turn = new ChatTurnViewModel(new ChatTurnRecord("file-match-display", "Request", "Answer",
            "Fixture", "Offline", "", Time, [item], [], Execution: new(Selection, null, null), WorkLog: MakeWork(0)));
        var work = new TurnWorkLogView { DataContext = turn };
        var window = new Window { Width = 800, Height = 690, Content = new StackPanel { Children = { work } } };
        window.Show();
        try
        {
            Pump(170);
            if (!turn.ShowWorkDetails) Click(window, work.FindControl<Button>("TurnWorkHeader")!);
            Pump(260);
            var group = work.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader"));
            if (group?.DataContext is TurnActivityGroupViewModel { IsExpanded: false })
                Click(window, group, 200);
            var step = work.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && button.Classes.Contains("workStep"));
            Click(window, step, 220);
            var output = work.GetVisualDescendants().OfType<FindTextBlock>()
                .Single(block => block.IsEffectivelyVisible && block.Text == grouped);
            Require(ShellCommandAppearance.GetSource(output) is null &&
                !work.GetVisualDescendants().OfType<InlineFileChip>().Any(chip => chip.IsEffectivelyVisible),
                "native search disclosure preserves file grouping, line order, and whitespace without styling as shell or making paths actionable");
        }
        finally { window.Close(); }
    }
}
