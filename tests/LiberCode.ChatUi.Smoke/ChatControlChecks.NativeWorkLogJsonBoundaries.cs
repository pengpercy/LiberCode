using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorkLogJsonBoundaries(bool dark)
    {
        var classify = typeof(FindTextBlock).Assembly.GetType("LiberCode.Controls.WorkLogJsonClassifier", true)!
            .GetMethod("IsJsonToolText", BindingFlags.Static | BindingFlags.NonPublic)!;
        bool Classify(string? source) => (bool)classify.Invoke(null, [source])!;
        (string? Source, bool Expected)[] cases =
        [
            // Both exact frozen itemDetail.test.ts:26 parameter vectors.
            ("{\"screenshot\":{\"mimeType\":\"image/png\"}}", true),
            ("{\"count\":1}\n\nFinished.", false),
            ("null", true), ("true", true), ("-0.123e+3", true), ("\"text\"", true),
            ("{\"a\":1,\"a\":2,\"wide\":9007199254740993}", true),
            ("{\"a\":1}\n\n[2,3]", true),
            ("1\r\n \r\nfalse", true),
            ("{\"a\":1}\n \t[2,3]\n{\"b\":false}", true),
            ("{\"a\":1}\n \ttrue", false), ("1\n2", false),
            ("{\"a\":1}\nnot json", false),
            ("{\"a\":1,}", false), ("/*comment*/{}", false), ("{\"a\":", false),
            ("[1,2] trailing", false), ("{\"a\":\"\ud800\"}", false),
            (TimelineToolOutput.TruncationMarker + "{\"a\":1}", false),
            ("\"" + new string('x', TimelineToolOutput.MaximumCharacters - 2) + "\"", true),
            ("\"" + new string('x', TimelineToolOutput.MaximumCharacters - 1) + "\"", false),
            (new string('[', 65) + "0" + new string(']', 65), false),
            (string.Concat(Enumerable.Repeat("{}\n", TimelineToolOutput.MaximumLines)), false),
            ("", false), (" \t\r\n", false), (null, false)
        ];
        for (var i = 0; i < cases.Length; i++)
            Require(Classify(cases[i].Source) == cases[i].Expected,
                $"native worklog JSON classifier vector {i + 1} must equal its expected result");
        Console.WriteLine($"native worklog JSON classifier accepted: {cases.Length}/{cases.Length}, frozen vectors 2/2");

        const string first = "{\"a\":true}";
        const string mixed = "x\n{\"a\":1}\nFinished.";
        const string last = "{\"prefix\":0,\"a\":false}";
        const string id = "offline-json-owner";
        var initial = new TurnActivityItem(id, ActivityKind.Tool, "synthetic result", "", Time,
            CommandOutput: first, Lifecycle: TurnActivityLifecycle.Completed);
        var turn = new ChatTurnViewModel(new ChatTurnRecord("turn-" + id, "Local prompt", "Local reply",
            "Fixture", "Offline", "", Time, [initial], [], Execution: new(Selection, null, null),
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
            var step = work.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                b.Classes.Contains("workStep") && b.DataContext is TurnActivityViewModel { Item.Id: id });
            var owner = (TurnActivityViewModel)step.DataContext!;
            Click(window, step, 240);
            var update = typeof(TurnActivityViewModel).GetMethod("UpdateItem", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var block = work.GetVisualDescendants().OfType<FindTextBlock>().Single(b => b.IsEffectivelyVisible &&
                ReferenceEquals(b.DataContext, owner) && b.WorkLogOutput == first);
            var find = typeof(FindTextBlock).GetMethod("FindSpans", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var copy = typeof(FindTextBlock).GetMethod("CopyText", BindingFlags.Instance | BindingFlags.NonPublic)!;
            block.FindQuery = "a";
            var previous = AssertLiteral(first, colored: true, expectedFindOffset: first.IndexOf('a'));
            block.SelectionStart = 0; block.SelectionEnd = first.Length;
            update.Invoke(owner, [initial with { CommandOutput = mixed }, null]);
            Pump(170);
            AssertLiteral(mixed, colored: false, expectedFindOffset: mixed.IndexOf('a'));
            Require(block.Inlines?.OfType<Run>().Any(run => ReferenceEquals(run, previous)) != true,
                "native worklog JSON: mixed replacement drops the previous owner's colored runs");
            update.Invoke(owner, [initial with { CommandOutput = last }, null]);
            Pump(170);
            var current = AssertLiteral(last, colored: true, expectedFindOffset: last.IndexOf('a'));
            Require(!ReferenceEquals(previous, current), "native worklog JSON: valid replacement uses fresh native runs");
            var before = (current!.Foreground as ISolidColorBrush)!.Color;
            block.SelectionStart = 0; block.SelectionEnd = last.Length;
            window.RequestedThemeVariant = dark ? ThemeVariant.Light : ThemeVariant.Dark;
            Pump(170);
            Require(ReferenceEquals(current, AssertLiteral(last, colored: true, expectedFindOffset: last.IndexOf('a'))) &&
                (current.Foreground as ISolidColorBrush)!.Color != before && block.SelectedText == last &&
                (string)copy.Invoke(block, [])! == last,
                "native worklog JSON: theme updates the current runs in place and preserves native selection");

            // Recycle the same realized native output binding onto a different
            // offline owner. Its prior selection must never become selected data
            // in the other activity.
            const string reboundText = "{\"new\":0,\"a\":true}";
            var reboundItem = initial with { Id = "other-offline-json-owner", CommandOutput = reboundText };
            var reboundOwner = new TurnActivityViewModel(reboundItem, null);
            block.DataContext = reboundOwner;
            Pump(170);
            Require(owner.Item.CommandOutput == last && reboundOwner.Item.CommandOutput == reboundText &&
                block.SelectionStart == 0 && block.SelectionEnd == 0,
                "native worklog JSON: rebinding clears prior owner's selection without altering either history item");
            owner = reboundOwner;
            AssertLiteral(reboundText, colored: true, expectedFindOffset: reboundText.IndexOf('a'));

            Run? AssertLiteral(string expected, bool colored, int expectedFindOffset)
            {
                Require(ReferenceEquals(block.DataContext, owner) && block.IsEffectivelyVisible &&
                        block.WorkLogOutput == expected && owner.Item.CommandOutput == expected &&
                        (block.Text ?? string.Concat(block.Inlines?.OfType<Run>().Select(run => run.Text) ?? [])) == expected,
                    "native worklog JSON: same owner's actual mounted control retains exact current literal");
                var visibleColors = block.Inlines?.OfType<Run>().Where(run => run.Foreground is ISolidColorBrush tint &&
                    (block.Foreground is not ISolidColorBrush baseline || baseline.Color != tint.Color)).ToArray() ?? [];
                Require((visibleColors.Length > 0) == colored,
                    "native worklog JSON: same native control replaces/reset colors on each update");
                var spans = (ValueTuple<int,int>[])find.Invoke(block, [])!;
                Require(spans.Contains((expectedFindOffset, 1)),
                    "native worklog JSON: same query recomputes the actual new source offsets");
                Require(block.SelectionStart <= expected.Length && block.SelectionEnd <= expected.Length,
                    "native worklog JSON: source replacement clamps native selection");
                return visibleColors.FirstOrDefault(run => run.Text == "\"a\"");
            }
        }
        finally { window.Close(); }
        Console.WriteLine("native worklog JSON boundaries accepted: same owner valid/mixed/valid, raw Find and selection, theme in-place, new owner selection cleared");
    }
}
