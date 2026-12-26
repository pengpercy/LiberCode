using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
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
    // Frozen itemDetail.test.ts:206 native OpenCode headerless numbered variant.
    internal static void NativeOpenCodeHeaderlessReadExcerpt()
    {
        const string pathLabel = "/repo/src/main.ts";
        const string wire = "1: hello\n2: </content> literal\n3: world";
        const string expected = "hello\n</content> literal\nworld";
        var raw = JsonSerializer.SerializeToElement(new
        {
            id = "offline-read-fixture", type = "tool", tool = "read",
            state = new { status = "completed", title = "read", input = new { filePath = pathLabel }, output = wire }
        });
        var original = raw.GetRawText();
        var projector = typeof(ProviderStreamEvent).Assembly.GetType("LiberCode.Providers.OpenCodeServerTurn", throwOnError: true)!
            .GetMethod("ProjectToolActivity", BindingFlags.Static | BindingFlags.NonPublic)!;
        var evt = (ProviderStreamEvent)projector.Invoke(null, [raw])!;
        Require(raw.GetProperty("state").GetProperty("output").GetString() == wire &&
            evt is { Kind: ProviderStreamEventKind.ToolCallCompleted, ActivityId: "offline-read-fixture",
                ToolName: "read", Text: "read", ToolFailed: false, ChangedFiles: null, CommandExitCode: null } &&
            (evt.Activity ?? ToolActivityProjection.Classify(evt.ToolName)) == ActivityKind.ReadOrSearch && evt.SearchDisplay is null,
            "exact synthetic completed read reaches the existing actual provider projector");
        var incoming = new TurnActivityItem("read-completed", ActivityKind.ReadOrSearch, "read", "", Time,
            CommandOutput: TimelineToolOutput.RetainTail(evt.Detail), Lifecycle: TurnActivityLifecycle.Completed);
        var items = new List<TurnActivityItem>();
        var projection = new ToolActivityProjection();
        projection.Apply(items, new TurnActivityItem("same-read-row", ActivityKind.ReadOrSearch, "read", "", Time,
            Lifecycle: TurnActivityLifecycle.Running), evt.ActivityId, evt.ToolName, completed: false);
        projection.Apply(items, incoming, evt.ActivityId, evt.ToolName, completed: true);
        Require(items is [{ Id: "same-read-row", Kind: ActivityKind.ReadOrSearch, Lifecycle: TurnActivityLifecycle.Completed }],
            "actual keyed completion retains the exact original native row");
        var bytes = JsonSerializer.Serialize(items[0], LiberCodeJsonContext.Default.TurnActivityItem);
        var restored = JsonSerializer.Deserialize(bytes, LiberCodeJsonContext.Default.TurnActivityItem)!;
        Require(restored.CommandOutput == evt.Detail && restored.ChangedFiles is null && raw.GetRawText() == original,
            "native history roundtrip preserves only the actual inert provider projection");
        var turn = new ChatTurnViewModel(new ChatTurnRecord("offline-read-display", "Local prompt", "Local completed reply",
            "Fixture", "Offline", "", Time, [restored], [], Execution: new(Selection, null, null), WorkLog: MakeWork(0)));
        var work = new TurnWorkLogView { DataContext = turn };
        var window = new Window { Width = 800, Height = 690, Content = new StackPanel { Children = { work } } };
        window.Show(); window.Activate();
        try
        {
            Pump(170);
            if (!turn.ShowWorkDetails) Click(window, work.FindControl<Button>("TurnWorkHeader")!);
            Pump(200);
            var group = work.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader"));
            if (group?.DataContext is TurnActivityGroupViewModel { IsExpanded: false }) Click(window, group, 180);
            bool Owned(Control control) => control.IsEffectivelyVisible && control.Bounds.Height > 0 &&
                control.DataContext is TurnActivityViewModel { Item.Id: "same-read-row", Item.Title: "read",
                    Item.Kind: ActivityKind.ReadOrSearch, Item.Lifecycle: TurnActivityLifecycle.Completed };
            Button? Step() => work.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.Classes.Contains("workStep") && Owned(button));
            Border? StaticRow() => work.GetVisualDescendants().OfType<Border>()
                .SingleOrDefault(border => border.Classes.Contains("workStatic") && Owned(border));
            WaitFor(() => Step() is not null || StaticRow() is not null, "the exact completed read row mounts in the actual native work log");
            Console.WriteLine("native OpenCode headerless read preflight: exact native completed three-line wire, keyed history and owned mounted read row, no tool or file access");
            if (evt.Detail is null && Step() is null && StaticRow() is not null)
                Console.WriteLine("native OpenCode headerless read old outcome: native completed read is static and has no received excerpt disclosure");
            Require(Step() is not null,
                "native OpenCode headerless read red: completed native read must display exact received one-based text without line prefixes");
            Click(window, Step()!, 220);
            var show = work.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible && x.Classes.Contains("workOutput"));
            bool ExactOutputVisible() => work.GetVisualDescendants().OfType<FindTextBlock>().Any(x =>
                x.IsEffectivelyVisible && x.Bounds.Height > 0 && x.Text == expected);
            Require(show.DataContext is TurnActivityViewModel { Item.Id: "same-read-row", IsOutputExpanded: true },
                "the actual completed read output disclosure starts expanded for its owning row");
            WaitFor(ExactOutputVisible, "actual native read initially mounts exact unnumbered text and literal closing-tag text");
            Click(window, show);
            WaitFor(() => show.DataContext is TurnActivityViewModel { Item.Id: "same-read-row", IsOutputExpanded: false } &&
                !ExactOutputVisible(), "physical native read output disclosure closes the exact text");
            Click(window, show);
            WaitFor(() => show.DataContext is TurnActivityViewModel { Item.Id: "same-read-row", IsOutputExpanded: true } &&
                ExactOutputVisible(), "actual native read output mounts exact unnumbered text and literal closing-tag text");
            Require(!work.GetVisualDescendants().OfType<InlineFileChip>().Any(chip => chip.IsEffectivelyVisible) &&
                raw.GetRawText() == original && evt.Detail == expected,
                "provider-reported file label is inert and cannot authorize navigation or change original frame");
            // Directly exercise the same native projector, not a test parser.
            Require(Project("1: a\r\n2:\r\n3: \t b").Detail == "a\n\n\t b",
                "exact native one-based text preserves blank rows, tabs and indentation");
            foreach (var refused in new[] { "opaque output", "1: x", "0: x\n1: y",
                "2: x\n3: y", "01: x\n2: y", "1: x\n3: y", "1: x\n1: y",
                "1:x\n2: y", "1: x\n2: y\n", "1: x\r2: y", "1: x\n2: \u202e",
                "1: x\n2: \ufffd", "1: x\n2: " + new string('a', TimelineToolOutput.MaximumCharacters),
                string.Join('\n', Enumerable.Range(1, TimelineToolOutput.MaximumLines + 1).Select(i => $"{i}: x")) })
                Require(Project(refused).Detail is null, "ambiguous, malformed or over-budget native read does not invent an excerpt");
            Require(Project(wire, "running").Detail is null && Project(wire, "error").Detail is null &&
                Project(wire, tool: "Read").Detail is null && Project(wire, tool: "glob").Detail is null &&
                Project(wire, id: "").Detail is null && Project(wire, path: "/repo/../src/main.ts").Detail is null,
                "wrong native identity, incomplete or failed state or ambiguous path cannot acquire a read excerpt");
            using var duplicate = JsonDocument.Parse("{\"id\":\"read\",\"type\":\"tool\",\"tool\":\"read\",\"state\":{\"status\":\"completed\",\"input\":{\"filePath\":\"/repo/src/main.ts\",\"filePath\":\"/repo/src/main.ts\"},\"output\":" + JsonSerializer.Serialize(wire) + "}}");
            Require(((ProviderStreamEvent)projector.Invoke(null, [duplicate.RootElement])!).Detail is null,
                "duplicate native input field remains refused");
            Console.WriteLine("native OpenCode headerless read accepted: exact inert one-based text, literal closing tag, keyed roundtrip, physical disclosure and ambiguous native refusals");

            ProviderStreamEvent Project(string text, string status = "completed", string tool = "read",
                string id = "offline-headerless-read", string path = pathLabel)
            {
                var frame = JsonSerializer.SerializeToElement(new { id, type = "tool", tool,
                    state = new { status, title = "read", input = new { filePath = path }, output = text } });
                var originalFrame = frame.GetRawText();
                var result = (ProviderStreamEvent)projector.Invoke(null, [frame])!;
                Require(frame.GetRawText() == originalFrame && result.ChangedFiles is null &&
                    result.CommandExitCode is null && result.SearchDisplay is null,
                    "native projection does not alter wire or create file/action authority");
                return result;
            }
        }
        finally { window.Close(); }
    }
}
