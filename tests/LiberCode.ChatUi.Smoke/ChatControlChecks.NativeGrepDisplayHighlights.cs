using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeGrepDisplayHighlights()
    {
        // Frozen FileSearchResults.browser.test.tsx:11, 91779ad5e768915c.
        // The provider projection sees a synthetic JSON frame; no provider or
        // shell runs, and these reported path labels are never opened.
        const string interleaved = "src/one.ts:1:export const heading = \"intro\";\n" +
            "src/two.ts:4:export const second = 2;\n" +
            "src/one.ts:3:    export const footer = \"outro\";";
        const string grouped = "src/one.ts\n  1: export const heading = \"intro\";\n" +
            "  3:     export const footer = \"outro\";\n\n" +
            "src/two.ts\n  4: export const second = 2;";
        const string pattern = @"export const \w+";
        var openCode = typeof(ProviderStreamEvent).Assembly.GetType("LiberCode.Providers.OpenCodeServerTurn", throwOnError: true)!;
        var project = openCode.GetMethod("ProjectToolActivity", BindingFlags.Static | BindingFlags.NonPublic)!;

        ProviderStreamEvent Frame(string expression, string tool = "grep")
        {
            using var data = new MemoryStream();
            using (var writer = new Utf8JsonWriter(data))
            {
                writer.WriteStartObject();
                writer.WriteString("id", "offline-fixture-grep");
                writer.WriteString("tool", tool);
                writer.WriteStartObject("state");
                writer.WriteString("status", "completed");
                writer.WriteStartObject("input");
                writer.WriteString("pattern", expression);
                writer.WriteString("path", "src");
                writer.WriteEndObject();
                writer.WriteString("output", interleaved);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            using var message = JsonDocument.Parse(data.ToArray());
            return (ProviderStreamEvent)project.Invoke(null, [message.RootElement])!;
        }
        var eventFrame = Frame(pattern);
        Require(eventFrame is { Kind: ProviderStreamEventKind.ToolCallCompleted, ToolFailed: false,
            ToolName: "grep", Detail: grouped }, "actual offline provider projection owns the raw grouped search output");
        var trait = typeof(ProviderStreamEvent).GetProperty("SearchDisplay");
        var traitInItem = typeof(TurnActivityItem).GetProperty("SearchDisplay");
        var activity = new TurnActivityItem("grep-complete", ActivityKind.Search, "grep", "", Time,
            CommandOutput: eventFrame.Detail, Lifecycle: TurnActivityLifecycle.Completed);
        if (trait is not null && traitInItem is not null)
            traitInItem.SetValue(activity, trait.GetValue(eventFrame));
        var rows = new List<TurnActivityItem>();
        var projection = new ToolActivityProjection();
        projection.Apply(rows, new TurnActivityItem("same-live-id", ActivityKind.Search, "grep", "", Time,
            Lifecycle: TurnActivityLifecycle.Running), eventFrame.ActivityId, "grep", completed: false);
        projection.Apply(rows, activity, eventFrame.ActivityId, "grep", completed: true);
        Require(rows is [{ Id: "same-live-id", Kind: ActivityKind.Search, Lifecycle: TurnActivityLifecycle.Completed,
            CommandOutput: grouped }], "completion remains one real projected activity with exact original inert output");
        var bytes = JsonSerializer.Serialize(rows[0], LiberCodeJsonContext.Default.TurnActivityItem);
        Require(!bytes.Contains("pattern", StringComparison.OrdinalIgnoreCase),
            "the raw regex is never serialized in activity history");
        var restored = JsonSerializer.Deserialize(bytes, LiberCodeJsonContext.Default.TurnActivityItem)!;
        var turn = new ChatTurnViewModel(new ChatTurnRecord("inert-grep-display", "Request", "Answer", "Fixture",
            "Offline", "", Time, [restored], [], Execution: new(Selection, null, null), WorkLog: MakeWork(0)));
        var work = new TurnWorkLogView { DataContext = turn };
        var window = new Window { Width = 800, Height = 690, Content = new StackPanel { Children = { work } } };
        window.Show();
        window.Activate();
        try
        {
            Pump(170);
            if (!turn.ShowWorkDetails) Click(window, work.FindControl<Button>("TurnWorkHeader")!);
            Pump(200);
            var group = work.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader"));
            if (group?.DataContext is TurnActivityGroupViewModel { IsExpanded: false }) Click(window, group, 180);
            var step = work.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && button.Classes.Contains("workStep"));
            Click(window, step, 220);
            Control[] Groups() => work.GetVisualDescendants().OfType<Control>()
                .Where(x => x.IsEffectivelyVisible && x.Bounds.Height > 0 && x.Name == "WorkSearchGroup").ToArray();
            FindTextBlock? Plain() => work.GetVisualDescendants().OfType<FindTextBlock>()
                .SingleOrDefault(x => x.IsEffectivelyVisible && x.Bounds.Height > 0 && x.Text == grouped);
            WaitFor(() => Groups().Length == 2 || Plain() is not null, "the actual provider search disclosure is mounted");
            Console.WriteLine("W1135 native preflight: the completed offline grep and exact original grouped rows reached the mounted disclosure.");
            if (Groups().Length == 0 && Plain() is not null &&
                !work.GetVisualDescendants().OfType<TextBlock>().Any(x => x.IsEffectivelyVisible && x.Name == "WorkSearchMatchCount"))
                Console.WriteLine("W1135 native old outcome: only the plain grouped grep body appeared, without match count or marked runs.");

            var sections = Groups();
            Require(sections.Length == 2, "W1135 red: the native completed search must show two structured inert result groups.");
            var paths = sections.Select(section => section.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.Name == "WorkSearchPathLabel").Text);
            Require(paths.SequenceEqual(["src/one.ts", "src/two.ts"]), "exact first-seen provider group ordering");
            var counts = sections.SelectMany(section => section.GetVisualDescendants().OfType<TextBlock>())
                .Where(x => x.Name == "WorkSearchMatchCount" && x.IsEffectivelyVisible).Select(x => x.Text);
            Require(counts.ToArray() is ["2 matches"] or ["2 处文件搜索匹配"], "only the two-result file receives a visible count badge");

            var lineNumbers = sections.SelectMany(section => section.GetVisualDescendants().OfType<TextBlock>())
                .Where(x => x.Name == "WorkSearchLineNumber" && x.IsEffectivelyVisible).Select(x => x.Text);
            Require(lineNumbers.SequenceEqual(["1", "3", "4"]), "file groups preserve exactly the original line order");
            var previews = sections.SelectMany(section => section.GetVisualDescendants().OfType<SelectableTextBlock>())
                .Where(x => x.Name == "WorkSearchMarkedPreview" && x.IsEffectivelyVisible).ToArray();
            Require(previews.Select(x => string.Concat(x.Inlines!.OfType<Run>().Select(run => run.Text)))
                .SequenceEqual(["export const heading = \"intro\";", "    export const footer = \"outro\";", "export const second = 2;"]),
                "all exact sanitized preview content and original indentation remain visible");
            var marks = previews.SelectMany(x => x.Inlines!.OfType<Run>())
                .Where(run => run.FontWeight == FontWeight.SemiBold && run.Background is not null).Select(run => run.Text);
            Require(marks.SequenceEqual(["export const heading", "export const footer", "export const second"]),
                "the three expected regex hits use actual themed highlight runs, not path/line labels");

            // Bind each visible line and badge to its exact section, not
            // merely flattened rows; this is the complete frozen assertion.
            string?[] Numbers(Control section) => section.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.Name == "WorkSearchLineNumber" && text.IsEffectivelyVisible).Select(text => text.Text).ToArray();
            string?[] Badges(Control section) => section.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.Name == "WorkSearchMatchCount" && text.IsEffectivelyVisible).Select(text => text.Text).ToArray();
            Require(Numbers(sections[0]).SequenceEqual(["1", "3"]) &&
                Numbers(sections[1]).SequenceEqual(["4"]) &&
                (Badges(sections[0]) is ["2 matches"] or ["2 处文件搜索匹配"]) &&
                Badges(sections[1]).Length == 0,
                "the exact first file owns its two rows and count; only the second file owns line four");
            string[] expectedMarks = ["export const heading", "export const footer", "export const second"];
            Require(previews.Length == expectedMarks.Length && previews.Zip(expectedMarks).All(pair =>
                pair.First.Inlines is { } inlines && inlines.OfType<Run>()
                    .Where(run => run.FontWeight == FontWeight.SemiBold && run.Background is not null)
                    .Select(run => run.Text).SequenceEqual([pair.Second])),
                "each exact mounted preview owns only its own expected highlighted expression");
            // Each visible line number and preview must share the exact
            // same mounted Grid row and data owner within the right section.
            (string Number, string Preview, string Mark)[][] expectedSections =
            [
                [("1", """export const heading = "intro";""", "export const heading"),
                 ("3", """    export const footer = "outro";""", "export const footer")],
                [("4", "export const second = 2;", "export const second")]
            ];
            for (var sectionIndex = 0; sectionIndex < sections.Length; sectionIndex++)
            {
                var ownedPreviews = sections[sectionIndex].GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Where(preview => preview.Name == "WorkSearchMarkedPreview" && preview.IsEffectivelyVisible).ToArray();
                var expectedRows = expectedSections[sectionIndex];
                Require(ownedPreviews.Length == expectedRows.Length, "each actual section owns precisely its frozen previews");
                for (var rowIndex = 0; rowIndex < ownedPreviews.Length; rowIndex++)
                {
                    var preview = ownedPreviews[rowIndex];
                    var expectedRow = expectedRows[rowIndex];
                    Require(preview.GetVisualParent() is Grid row &&
                        row.Children.OfType<TextBlock>().SingleOrDefault(text => text.Name == "WorkSearchLineNumber") is
                            { IsEffectivelyVisible: true } number &&
                        ReferenceEquals(number.DataContext, preview.DataContext) &&
                        ReferenceEquals(row.DataContext, preview.DataContext) && number.Text == expectedRow.Number &&
                        preview.Inlines is { } runs &&
                        string.Concat(runs.OfType<Run>().Select(run => run.Text)) == expectedRow.Preview &&
                        runs.OfType<Run>().Where(run => run.FontWeight == FontWeight.SemiBold && run.Background is not null)
                            .Select(run => run.Text).SequenceEqual([expectedRow.Mark]),
                        "actual same section/row/owner has exact line number, authored preview and highlight");
                }
            }
            Console.WriteLine("Native frozen grep :11 exact section ownership: first file lines 1 and 3 with count 2, second line 4 without badge, each expected highlight in its actual preview.");
            Require(!sections.SelectMany(section => section.GetVisualDescendants())
                .Any(child => child is Button or InlineFileChip), "the marked output and reported path labels are inert");

            var raw = work.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible && x.Classes.Contains("workOutput"));
            Click(window, raw);
            WaitFor(() => Plain() is not null, "the unchanged original text remains selectable through its explicit disclosure");
            Require(trait!.GetValue(Frame(@"(?=export)")) is null &&
                trait.GetValue(Frame(pattern, "glob")) is null, "unsupported nonbacktracking syntax and non-grep tools get no expanded display metadata");
            Console.WriteLine("W1135 native Files matches: two inert groups, one count badge, and three exact marks without running or opening anything.");
        }
        finally { window.Close(); }
    }
}
