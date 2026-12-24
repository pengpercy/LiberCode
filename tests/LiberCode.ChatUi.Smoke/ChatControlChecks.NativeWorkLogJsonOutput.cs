using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorkLogJsonOutput(bool dark)
    {
        // Frozen itemDetail.test.ts:26, both exact parameterized texts.
        // Only inert completed local history rows; no tool dispatch or access.
        const string json = "{\"screenshot\":{\"mimeType\":\"image/png\"}}";
        const string mixed = "{\"count\":1}\n\nFinished.";
        var mixedStyled = Inspect("mixed", mixed, "Finished.");
        var jsonStyled = Inspect("json", json, "mimeType");
        Console.WriteLine($"native worklog JSON classifications: exact mixed={mixedStyled}, exact JSON={jsonStyled}");
        Require(!mixedStyled, "native worklog JSON: mixed JSON plus status prose must remain plain");
        Require(jsonStyled, "native worklog JSON red: valid complete JSON must have native syntax-colored output");
        Console.WriteLine("native worklog JSON accepted: frozen false and true, exact literal output and selection.");

        bool Inspect(string label, string source, string keyword)
        {
            var id = "offline-worklog-json-" + label;
            var item = new TurnActivityItem(id, ActivityKind.Tool, "synthetic result", "", Time,
                CommandOutput: source, Lifecycle: TurnActivityLifecycle.Completed);
            var turn = new ChatTurnViewModel(new ChatTurnRecord("turn-" + id, "Local prompt", "Local reply",
                "Fixture", "Offline", "", Time, [item], [], Execution: new(Selection, null, null),
                WorkLog: MakeWork(0)));
            var work = new TurnWorkLogView { DataContext = turn };
            var window = new Window { Width = 800, Height = 690, Content = new StackPanel { Children = { work } },
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
            window.Show(); window.Activate();
            try
            {
                Pump(170);
                if (!turn.ShowWorkDetails) Click(window, work.FindControl<Button>("TurnWorkHeader")!);
                Pump(200);
                var group = work.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(b => b.IsEffectivelyVisible && b.Classes.Contains("workGroupHeader"));
                if (group?.DataContext is TurnActivityGroupViewModel { IsExpanded: false })
                    Click(window, group, 200);
                bool Owned(Control c) => c.IsEffectivelyVisible && c.Bounds.Height > 0 &&
                    c.DataContext is TurnActivityViewModel row && row.Item.Id == id &&
                    row.Item.Kind == ActivityKind.Tool && row.Item.Lifecycle == TurnActivityLifecycle.Completed &&
                    row.Item.CommandOutput == source;
                var step = work.GetVisualDescendants().OfType<Button>()
                    .Single(b => Owned(b) && b.Classes.Contains("workStep"));
                Click(window, step, 240);
                var output = work.GetVisualDescendants().OfType<Button>()
                    .Single(b => Owned(b) && b.Classes.Contains("workOutput"));
                if (output.DataContext is TurnActivityViewModel { IsOutputExpanded: false })
                    Click(window, output, 250);

                FindTextBlock? VisibleOutput() => work.GetVisualDescendants().OfType<FindTextBlock>()
                    .SingleOrDefault(b => Owned(b) && b.Classes.Contains("mono") && Literal(b) == source);
                var block = VisibleOutput();
                Require(block is not null, "native worklog JSON preflight: exact owned literal output is mounted");
                Require(!work.GetVisualDescendants().OfType<InlineFileChip>().Any(c => c.IsEffectivelyVisible) &&
                        !work.GetVisualDescendants().OfType<Image>().Any(c => c.IsEffectivelyVisible),
                    "native worklog JSON: literal field names do not create file or image controls");

                // Inspect actual native runs, not a classifier called by the fixture.
                var colored = block!.Inlines?.OfType<Run>().Where(run => run.Foreground is ISolidColorBrush brush &&
                    (block.Foreground is not ISolidColorBrush baseline || baseline.Color != brush.Color)).ToArray() ?? [];
                bool styled = colored.Length != 0;
                if (label == "json" && styled)
                    Require(colored.Any(run => run.Text == "\"mimeType\"") &&
                            colored.Any(run => run.Text == "\"image/png\""),
                        "native worklog JSON: original quoted key and string value receive actual native colors");
                Console.WriteLine($"native worklog JSON preflight {label}: exact owned text, actual colored runs={colored.Length}, theme={(dark ? "dark" : "light")}");

                var start = source.IndexOf(keyword, StringComparison.Ordinal);
                block.FindQuery = keyword;
                var find = typeof(FindTextBlock).GetMethod("FindSpans", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var spans = ((ValueTuple<int, int>[])find.Invoke(block, [])!);
                Require(spans.Length == 1 && spans[0] == (start, keyword.Length),
                    "native worklog JSON: Find offsets remain original across runs");
                block.SelectionStart = 0; block.SelectionEnd = source.Length;
                var copy = typeof(FindTextBlock).GetMethod("CopyText", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Require(block.SelectedText == source && (string)copy.Invoke(block, [])! == source,
                    "native worklog JSON: native selection and copy preserve exact line breaks and text");
                block.SelectionStart = block.SelectionEnd = 0;
                Click(window, output, 270);
                Require(VisibleOutput() is null && output.DataContext is TurnActivityViewModel { IsOutputExpanded: false },
                    "native worklog JSON: folding hides the exact owned output");
                Click(window, output, 270);
                Require(VisibleOutput() is not null && item.CommandOutput == source,
                    "native worklog JSON: reopening restores the original literal payload");
                return styled;
            }
            finally { window.Close(); }
        }

        static string Literal(FindTextBlock block) => block.Text ??
            string.Concat(block.Inlines?.OfType<Run>().Select(run => run.Text) ?? []);
    }
}
