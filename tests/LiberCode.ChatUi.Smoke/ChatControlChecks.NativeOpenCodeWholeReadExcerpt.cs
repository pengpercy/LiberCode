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
    // Frozen itemDetail.test.ts:110 OpenCode 2 whole-read variant.
    internal static void NativeOpenCodeWholeReadExcerpt()
    {
        const string pathLabel = "/repo/src/main.ts";
        const string wire = "Read file " + pathLabel + ", lines 1-3\n1:   const rows = [\n2:\n3: \t];";
        const string expected = "  const rows = [\n\n\t];";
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
            Require(Step() is not null && evt.Detail is not null, "exact existing native read already has a real disclosure on both versions");
            Click(window, Step()!, 220);
            var show = work.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible && x.Classes.Contains("workOutput"));
            bool ExactOutputVisible() => work.GetVisualDescendants().OfType<FindTextBlock>().Any(x =>
                x.IsEffectivelyVisible && x.Bounds.Height > 0 && x.Text == expected);
            Require(show.DataContext is TurnActivityViewModel { Item.Id: "same-read-row", IsOutputExpanded: true },
                "the actual completed read output disclosure starts expanded for its owning row");
            bool OldNumberedVisible() => work.GetVisualDescendants().OfType<FindTextBlock>().Any(x =>
                x.IsEffectivelyVisible && x.Bounds.Height > 0 && x.Text == wire);
            WaitFor(() => ExactOutputVisible() || OldNumberedVisible(),
                "actual same completed native read mounts the exact original numbered wrapper or whole-read body");
            Require(restored.CommandOutput == evt.Detail && raw.GetRawText() == original &&
                (evt.Detail == wire || evt.Detail == expected),
                "exact native keyed history preserves the actual passive projection without rewriting the wire");
            Console.WriteLine("native OpenCode whole read preflight: exact completed matching wrapper and owned actual mounted disclosure, original wire unchanged");
            if (OldNumberedVisible()) Console.WriteLine("native OpenCode whole read old outcome: exact one-based wrapper and numbering remain visible");
            Require(ExactOutputVisible() && !OldNumberedVisible(),
                "native OpenCode whole read red: exact matching one-based read must display original body without wrapper or line numbers");
            Click(window, show);
            WaitFor(() => show.DataContext is TurnActivityViewModel { Item.Id: "same-read-row", IsOutputExpanded: false } &&
                !ExactOutputVisible(), "physical native read output disclosure closes the exact text");
            Click(window, show);
            WaitFor(() => show.DataContext is TurnActivityViewModel { Item.Id: "same-read-row", IsOutputExpanded: true } &&
                ExactOutputVisible(), "actual native whole-read disclosure mounts exact original body and indentation");
            Require(!work.GetVisualDescendants().OfType<InlineFileChip>().Any(chip => chip.IsEffectivelyVisible) &&
                raw.GetRawText() == original && evt.Detail == expected,
                "provider-reported file label is inert and cannot authorize navigation or change original frame");
            // The same real native projector preserves prior later-start
            // and headerless behavior; no tool invocation or file inspection.
            const string later = "Read file " + pathLabel + ", lines 21-23\n21:   const rows = [\n22:\n23: \t];";
            Require(Project(later).Detail == later &&
                Project("1: hello\n2: </content> literal\n3: world").Detail == "hello\n</content> literal\nworld",
                "existing later-start wrapped and headerless native output routes remain unchanged");
            Require(Project(wire.Replace("\n", "\r\n", StringComparison.Ordinal)).Detail == expected,
                "whole-read CRLF normalizes without dropping blank rows or indentation");
            foreach (var bad in new[]
            {
                wire.Replace(pathLabel, "/repo/src/other.ts", StringComparison.Ordinal),
                wire.Replace("lines 1-3", "lines 01-3", StringComparison.Ordinal),
                wire.Replace("lines 1-3", "lines 1-4", StringComparison.Ordinal),
                wire.Replace("2:", "3:", StringComparison.Ordinal),
                wire + "\n", wire.Replace("3: ", "3:", StringComparison.Ordinal),
                wire.Replace("const", "\u202econst", StringComparison.Ordinal),
            })
                Require(Project(bad).Detail is null, "mismatched, incomplete or invalid explicit read remains refused");
            Require(Project(wire, "running").Detail is null && Project(wire, "error").Detail is null &&
                Project(wire, tool: "Read").Detail is null && Project(wire, tool: "glob").Detail is null &&
                Project(wire, path: "/repo/../src/main.ts").Detail is null,
                "wrong state, tool or path cannot acquire native whole-read projection");
            using var bounded = JsonDocument.Parse("{\"id\":\"read\",\"type\":\"tool\",\"tool\":\"read\",\"state\":{\"status\":\"completed\",\"input\":{\"filePath\":\"/repo/src/main.ts\",\"limit\":3},\"output\":" + JsonSerializer.Serialize(wire) + "}}");
            Require(((ProviderStreamEvent)projector.Invoke(null, [bounded.RootElement])!).Detail is null,
                "bounded input remains outside the existing filePath-only native witness");
            Console.WriteLine("native OpenCode whole read accepted: exact one-based wrapper body, original wire and keyed history, physical disclosure, existing later-start and headerless routes unchanged");

            ProviderStreamEvent Project(string text, string status = "completed", string tool = "read", string path = pathLabel)
            {
                var frame = JsonSerializer.SerializeToElement(new { id = "offline-whole-read", type = "tool", tool,
                    state = new { status, title = "read", input = new { filePath = path }, output = text } });
                var originalFrame = frame.GetRawText();
                var result = (ProviderStreamEvent)projector.Invoke(null, [frame])!;
                Require(frame.GetRawText() == originalFrame && result.ChangedFiles is null &&
                    result.CommandExitCode is null && result.SearchDisplay is null,
                    "passive native projection leaves original frame and all action metadata unchanged");
                return result;
            }
        }
        finally { window.Close(); }
    }
}
