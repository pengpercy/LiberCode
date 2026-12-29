using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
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
    internal static void NativeOpenCodeLiteralTsvRead()
    {
        Require(OperatingSystem.IsLinux(), "native literal TSV read evidence is Linux-only");
        const string label = "/repo/colors.tsv";
        const string wire = "1\tred\n2\tblue\n";
        var projector = typeof(ProviderStreamEvent).Assembly.GetType("LiberCode.Providers.OpenCodeServerTurn", throwOnError: true)!
            .GetMethod("ProjectToolActivity", BindingFlags.Static | BindingFlags.NonPublic)!;
        JsonElement Frame(string output, string path = label, string status = "completed", string tool = "read",
            string id = "offline-tsv-read") => JsonSerializer.SerializeToElement(new { id, type = "tool", tool,
            state = new { status, title = "read", input = new { filePath = path }, output } });
        ProviderStreamEvent Project(JsonElement frame)
        {
            var original = frame.GetRawText();
            var result = (ProviderStreamEvent)projector.Invoke(null, [frame])!;
            Require(frame.GetRawText() == original && result.ChangedFiles is null &&
                result.CommandExitCode is null && result.SearchDisplay is null,
                "actual projector preserves received frame and never creates file or execution authority");
            return result;
        }

        var raw = Frame(wire);
        var originalRaw = raw.GetRawText();
        var evt = Project(raw);
        Require(evt is { Kind: ProviderStreamEventKind.ToolCallCompleted, ActivityId: "offline-tsv-read",
                ToolName: "read", Text: "read", ToolFailed: false } &&
            (evt.Activity ?? ToolActivityProjection.Classify(evt.ToolName)) == ActivityKind.ReadOrSearch &&
            raw.GetProperty("state").GetProperty("output").GetString() == wire,
            "the exact completed inert native Read activity exists before the new presentation");

        var items = new List<TurnActivityItem>();
        var projection = new ToolActivityProjection();
        projection.Apply(items, new TurnActivityItem("owned-tsv-read", ActivityKind.ReadOrSearch, "read", "", Time,
            Lifecycle: TurnActivityLifecycle.Running), evt.ActivityId, evt.ToolName, completed: false);
        projection.Apply(items, new TurnActivityItem("received-tsv-read", ActivityKind.ReadOrSearch, "read", "", Time,
            CommandOutput: TimelineToolOutput.RetainTail(evt.Detail), Lifecycle: TurnActivityLifecycle.Completed),
            evt.ActivityId, evt.ToolName, completed: true);
        Require(items is [{ Id: "owned-tsv-read", Kind: ActivityKind.ReadOrSearch,
                Lifecycle: TurnActivityLifecycle.Completed }],
            "real keyed completion retains exact native activity owner");
        var json = JsonSerializer.Serialize(items[0], LiberCodeJsonContext.Default.TurnActivityItem);
        var restored = JsonSerializer.Deserialize(json, LiberCodeJsonContext.Default.TurnActivityItem)!;
        Require(restored.CommandOutput == evt.Detail && restored.ChangedFiles is null && raw.GetRawText() == originalRaw,
            "actual history roundtrip retains only the passive projected detail");
        var selection = new ModelSelection("offline-opencode", ProviderDriverKind.OpenCode, "offline-fixture", "");
        var record = new ChatTurnRecord("offline-tsv-display", "Local prompt", "Local completed reply",
            "Fixture", "Offline", "", Time, [restored], [], Execution: new(selection, null, null), WorkLog: MakeWork(0));
        var turn = new ChatTurnViewModel(record);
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
                control.DataContext is TurnActivityViewModel { Item.Id: "owned-tsv-read", Item.Title: "read",
                    Item.Kind: ActivityKind.ReadOrSearch, Item.Lifecycle: TurnActivityLifecycle.Completed };
            Button? Step() => work.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.Classes.Contains("workStep") && Owned(button));
            Border? StaticRow() => work.GetVisualDescendants().OfType<Border>()
                .SingleOrDefault(border => border.Classes.Contains("workStatic") && Owned(border));
            WaitFor(() => Step() is not null || StaticRow() is not null, "exact completed Read row is actually mounted");
            Console.WriteLine("Native OpenCode TSV read preflight: exact completed received two-row literal, keyed native activity mounted, no file access.");
            if (evt.Detail is null && Step() is null && StaticRow() is not null)
                Console.WriteLine("Native OpenCode TSV read OLD red: the completed unnumbered TSV is a static row without the received text disclosure.");
            Require(evt.Detail == wire && Step() is not null,
                "actual native completed TSV must disclose exact numeric cells, tabs and final LF rather than omitting or renumbering");
            Click(window, Step()!, 220);
            var show = work.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("workOutput"));
            Require(show.DataContext is TurnActivityViewModel { Item.Id: "owned-tsv-read", IsOutputExpanded: true },
                "actual disclosure belongs to the same completed Read activity");
            var owner = (TurnActivityViewModel)show.DataContext!;
            FindTextBlock? Output() => work.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(text =>
                text.IsEffectivelyVisible && text.Bounds.Height > 0 &&
                ReferenceEquals(text.DataContext, owner) && text.Text == wire && text.WorkLogOutput == wire);
            WaitFor(() => Output() is not null, "actual native visible literal TSV includes both original tab cells and terminal LF");
            var output = Output()!;
            var clipboard = window.Clipboard!;
            clipboard.SetTextAsync("literal-tsv-clipboard-sentinel").GetAwaiter().GetResult();
            output.BringIntoView();
            Point? pointer = null;
            WaitFor(() =>
            {
                foreach (var y in new[] { 8d, 24d, output.Bounds.Height / 2 })
                {
                    if (output.TranslatePoint(new Point(output.Padding.Left + 8, y), window) is not { } point ||
                        window.InputHitTest(point) is not Visual hit || !(ReferenceEquals(hit, output) || output.IsVisualAncestorOf(hit)))
                        continue;
                    pointer = point; return true;
                }
                return false;
            }, "exact visible TSV owns actual pointer hit");
            var at = pointer!.Value;
            window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
            WaitFor(() => output.IsFocused, "actual literal Read output owns keyboard focus");
            window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
            window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
            WaitFor(() => output.SelectedText == wire, "physical Select All preserves original TSV and final LF");
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
            window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
            WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == wire,
                "physical clipboard exact literal TSV, no inferred line numbers or column trimming");
            Click(window, show);
            WaitFor(() => !owner.IsOutputExpanded && !output.IsEffectivelyVisible, "actual same-owner disclosure closes");
            Click(window, show);
            WaitFor(() => owner.IsOutputExpanded && Output() is not null, "actual same-owner disclosure reopens exact literal");
            Require(!work.GetVisualDescendants().OfType<InlineFileChip>().Any(chip => chip.IsEffectivelyVisible) &&
                evt.Detail == wire && restored.CommandOutput == wire && record.ReferencedFiles.Count == 0 &&
                raw.GetRawText() == originalRaw,
                "literal path label never becomes a file reference or navigation control and received frame remains unchanged");

            Require(Project(Frame("001\t red \n9\tblue:literal\n")).Detail == "001\t red \n9\tblue:literal\n",
                "first cell is data, not a line ordinal, and original spaces remain literal");
            foreach (var refused in new[] { "opaque output", "1\tred\n", "1\tred\n2\tblue",
                "1\tred\n2\tblue\n3\tgreen\n", "1\tred\tother\n2\tblue\n", "1\tred\r\n2\tblue\r\n",
                "red\t1\n2\tblue\n", "1\tred\n2\t\n", "1\tred\n2\t   \n", "1\tred\n2\t\u202e\n",
                "1\tred\n2\t\u001b\n", "1\tred\n2\t青\n", "12345678901\tred\n2\tblue\n",
                "1\t" + new string('a', 257) + "\n2\tx\n" })
                Require(Project(Frame(refused)).Detail is null, "unknown or out-of-bound shape retains original refusal");
            Require(Project(Frame(wire, path: "/repo/colors.csv")).Detail is null &&
                Project(Frame(wire, path: "colors.tsv")).Detail is null &&
                Project(Frame(wire, path: "/repo/../colors.tsv")).Detail is null &&
                Project(Frame(wire, status: "running")).Detail is null &&
                Project(Frame(wire, status: "error")).Detail is null &&
                Project(Frame(wire, tool: "Read")).Detail is null &&
                Project(Frame(wire, id: "")).Detail is null &&
                Project(Frame("1: red\n2: blue")).Detail == "red\nblue",
                "existing exact completed path/identity boundary and numbered Read semantics remain unchanged");
            using var duplicate = JsonDocument.Parse("{\"id\":\"offline-tsv-read\",\"type\":\"tool\",\"tool\":\"read\",\"state\":{\"status\":\"completed\",\"input\":{\"filePath\":\"/repo/colors.tsv\",\"filePath\":\"/repo/colors.tsv\"},\"output\":" +
                JsonSerializer.Serialize(wire) + "}}");
            Require(Project(duplicate.RootElement).Detail is null, "duplicate native input remains refused");
            Console.WriteLine("Native OpenCode TSV read accepted: exact inert two-row disclosure, physical clipboard, unchanged frame and existing refusals.");
        }
        finally { window.Close(); }
    }
}
