using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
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
    // Frozen provider-opencode/toolItems.test.ts:48: the two supplied literal
    // values, not a file_change/diff, provider call or file operation.
    internal static void NativeOpenCodeEditDeletionFrozen48()
    {
        const string file = "src/index.ts", old = "old\n", fallback = "fallback",
            id = "offline-edit-deletion", title = "edit";
        const string expected = "{\"oldString\":\"old\\n\",\"newString\":\"\"}";
        var adapter = typeof(ProviderStreamEvent).Assembly.GetType("LiberCode.Providers.OpenCodeServerTurn", throwOnError: true)!;
        var projector = adapter.GetMethod("ProjectToolActivity", BindingFlags.Static | BindingFlags.NonPublic)!;
        var frozenInput = new { filePath = file, oldString = old, newString = "", newText = fallback };
        var frozen = Frame(frozenInput);
        var evt = Project(frozen);
        Require(evt is { Kind: ProviderStreamEventKind.ToolCallCompleted, ActivityId: id, ToolName: title,
                Text: title, ToolFailed: false } && (evt.Activity ?? ToolActivityProjection.Classify(evt.ToolName)) == ActivityKind.FileEdit,
            "exact synthetic completed edit keeps the existing native tool classification and identity");
        var projection = new ToolActivityProjection();
        var items = new List<TurnActivityItem>();
        projection.Apply(items, new TurnActivityItem("same-edit-row", ActivityKind.FileEdit, title, "", Time,
            Lifecycle: TurnActivityLifecycle.Running), evt.ActivityId, evt.ToolName, completed: false);
        projection.Apply(items, new TurnActivityItem("separate-completion-id", ActivityKind.FileEdit, title, "", Time,
            CommandOutput: TimelineToolOutput.RetainTail(evt.Detail), Lifecycle: TurnActivityLifecycle.Completed),
            evt.ActivityId, evt.ToolName, completed: true);
        Require(items is [{ Id: "same-edit-row", Kind: ActivityKind.FileEdit, Lifecycle: TurnActivityLifecycle.Completed,
                ChangedFiles: null, AddedLines: null, RemovedLines: null }],
            "existing production keyed lifecycle preserves one exact original row, with no inferred file or diff counts");
        var stored = JsonSerializer.Serialize(items[0], LiberCodeJsonContext.Default.TurnActivityItem);
        var restored = JsonSerializer.Deserialize(stored, LiberCodeJsonContext.Default.TurnActivityItem)!;
        Require(restored.CommandOutput == evt.Detail && restored.ChangedFiles is null &&
            !stored.Contains(file, StringComparison.Ordinal) && !stored.Contains(fallback, StringComparison.Ordinal) &&
            frozen.GetProperty("state").GetProperty("input").GetProperty("oldString").GetString() == old &&
            frozen.GetProperty("state").GetProperty("input").GetProperty("newString").GetString() == "" &&
            frozen.GetProperty("state").GetProperty("input").GetProperty("newText").GetString() == fallback,
            "existing inert history roundtrip retains only the admitted projection; original input, empty value and ignored fallback unchanged");
        var selection = new ModelSelection("opencode-edit-fixture", ProviderDriverKind.OpenCode, "offline", "");
        var turn = new ChatTurnViewModel(new ChatTurnRecord("offline-edit-display", "Local prompt", "Local completed reply",
            "Fixture", "Offline", "", Time, [restored], [], Execution: new(selection, null, null), WorkLog: MakeWork(0)));
        var work = new TurnWorkLogView { DataContext = turn };
        var window = new Window { Width = 1000, Height = 780, Content = new StackPanel { Children = { work } } };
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
            bool Owned(Control control) => control.IsEffectivelyVisible && control.Bounds.Height > 0 &&
                control.DataContext is TurnActivityViewModel { Item.Id: "same-edit-row", Item.Title: title,
                    Item.Kind: ActivityKind.FileEdit, Item.Lifecycle: TurnActivityLifecycle.Completed, HasFile: false,
                    HasRecordedEdit: false, HasChangedFiles: false, HasDiff: false };
            Button? Step() => work.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.Classes.Contains("workStep") && Owned(button));
            Border? StaticRow() => work.GetVisualDescendants().OfType<Border>()
                .SingleOrDefault(border => border.Classes.Contains("workStatic") && Owned(border));
            FindTextBlock? VisibleOutput(TurnActivityViewModel owner) => work.GetVisualDescendants().OfType<FindTextBlock>()
                .SingleOrDefault(block => block.IsEffectivelyVisible && block.Bounds.Height > 0 &&
                    ReferenceEquals(block.DataContext, owner) && block.WorkLogOutput == expected && Literal(block) == expected);
            WaitFor(() => Step() is not null || StaticRow() is not null,
                "actual exact completed edit row is mounted under its keyed owner; no file or diff authority");
            var mounted = (TurnActivityViewModel)(Step()?.DataContext ?? StaticRow()!.DataContext)!;
            Require(!mounted.IsExpanded && VisibleOutput(mounted) is null &&
                !work.GetVisualDescendants().OfType<InlineFileChip>().Any(chip => chip.IsEffectivelyVisible),
                "existing ordinary edit disclosure starts closed and no path or edit affordance is visible");
            Console.WriteLine("Native OpenCode edit deletion preflight: exact supplied old LF, explicit empty and fallback retained in inert frame; actual keyed completed row has no file authority.");
            if (Step() is null && evt.Detail is null && !mounted.CanExpand && !mounted.HasCommandOutput)
                Console.WriteLine("Native OpenCode edit deletion OLD red: completed exact deletion has a static inert row without the two literal values.");
            Require(Step() is not null && evt.Detail == expected && mounted.HasCommandOutput,
                "native OpenCode edit deletion red: exact explicit empty must retain both supplied values without fallback or inferred patch");
            var step = Step()!;
            Require(ReferenceEquals(step.DataContext, mounted), "same completed owner owns the existing disclosure");
            Click(window, step, 220);
            var show = work.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("workOutput") && ReferenceEquals(button.DataContext, mounted));
            if (!mounted.IsOutputExpanded) Click(window, show, 180);
            WaitFor(() => VisibleOutput(mounted) is not null, "actual selected edit disclosure displays the two exact escaped JSON values");
            var output = VisibleOutput(mounted)!;
            Require(output.Inlines is { } runs && runs.OfType<Run>().Any(run => run.Foreground is not null) &&
                Literal(output) == expected && mounted.Item.CommandOutput == expected && mounted.File is null &&
                !mounted.HasRecordedEdit && !mounted.HasChangedFiles && !mounted.HasDiff &&
                !work.GetVisualDescendants().OfType<InlineFileChip>().Any(chip => chip.IsEffectivelyVisible),
                "actual syntax-colored JSON output remains literal and never creates path or diff authority");
            var clipboard = window.Clipboard!;
            clipboard.SetTextAsync("offline-edit-clipboard-sentinel").GetAwaiter().GetResult();
            output.BringIntoView();
            Point? point = null;
            WaitFor(() =>
            {
                foreach (var y in new[] { 8d, 16d, output.Bounds.Height / 2 })
                {
                    if (output.TranslatePoint(new Point(output.Padding.Left + 8, y), window) is not { } at ||
                        window.InputHitTest(at) is not Visual hit ||
                        !(ReferenceEquals(hit, output) || output.IsVisualAncestorOf(hit))) continue;
                    point = at;
                    return true;
                }
                return false;
            }, "actual disclosed JSON output owns a physical pointer");
            var at = point!.Value;
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            WaitFor(() => output.IsFocused, "actual inert selected output owns keyboard focus");
            window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
            window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
            WaitFor(() => output.SelectedText == expected, "physical Select All captures both exact literal values");
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
            window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
            WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expected,
                "actual clipboard transfers exact inert JSON, never a patch");
            var copied = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            Require(copied == expected, "actual clipboard still owns the same exact copied JSON");
            using var copiedJson = JsonDocument.Parse(copied!);
            var root = copiedJson.RootElement;
            Require(root.EnumerateObject().Select(property => property.Name).SequenceEqual(["oldString", "newString"]) &&
                root.GetProperty("oldString").GetString() == old && root.GetProperty("newString").GetString() == "" &&
                !stored.Contains(file, StringComparison.Ordinal) && !stored.Contains(fallback, StringComparison.Ordinal),
                "copied decoded old LF and authoritative empty new value preserve the exact frozen semantics without path or fallback retention");
            Click(window, show);
            WaitFor(() => !mounted.IsOutputExpanded && !output.IsEffectivelyVisible,
                "physical close hides the same existing literal output");
            Click(window, show);
            WaitFor(() => mounted.IsOutputExpanded && VisibleOutput(mounted) is not null,
                "physical reopen restores exact same literal selected output");
            Console.WriteLine("Native OpenCode edit deletion disclosure: actual keyed inert JSON, physical exact copy and decoded old LF and empty new value; no path or fallback.");

            Require(Project(Frame(new { filePath = file, oldString = old, newString = "" })).Detail == expected,
                "explicit empty is valid without an optional fallback");
            Require(Project(Parse("""{"id":"offline-edit-deletion","type":"tool","tool":"edit","metadata":null,"state":{"status":"completed","title":"edit","output":null,"metadata":null,"input":{"filePath":"src/index.ts","oldString":"old\n","newString":"","newText":"fallback"}}}""")).Detail == expected,
                "explicit null optional output and metadata are equivalent to absent, without gaining payload authority");
            var refused = new[]
            {
                Frame(new { filePath = file, oldString = old, newText = fallback }),
                Frame(new { filePath = file, oldString = old, newString = "nonempty", newText = fallback }),
                Frame(new { filePath = file, oldString = old, newString = (string?)null, newText = fallback }),
                Frame(new { filePath = file, oldString = "", newString = "" }),
                Frame(new { filePath = file, oldString = (string?)null, newString = "" }),
                Frame(new { filePath = (string?)null, oldString = old, newString = "" }),
                Frame(new { filePath = file, oldString = old, newString = "", newText = (string?)null }),
                Frame(new { filePath = file, oldString = "old", newString = "" }),
                Frame(new { filePath = file, oldString = "old\nother\n", newString = "" }),
                Frame(new { filePath = file, oldString = "old\r\n", newString = "" }),
                Frame(new { filePath = file, oldString = "old\t\n", newString = "" }),
                Frame(new { filePath = file, oldString = "old\u001b\n", newString = "" }),
                Frame(new { filePath = file, oldString = "old\u202e\n", newString = "" }),
                Frame(new { filePath = file, oldString = new string('x', 4096) + "\n", newString = "" }),
                Frame(new { filePath = file, oldString = old, newString = "", newText = new string('x', 257) }),
                Frame(new { filePath = file, oldString = old, newString = "", newText = "bad\n" }),
                Frame(new { filePath = "/src/index.ts", oldString = old, newString = "" }),
                Frame(new { filePath = "src/../index.ts", oldString = old, newString = "" }),
                Frame(new { filePath = "src\\index.ts", oldString = old, newString = "" }),
                Frame(new { filePath = file, oldString = old, newString = "", content = "other" }),
                Frame(new { filePath = file, oldText = old, newString = "" }),
                Frame(new { filePath = file, oldString = old, newString = "", offset = 12 }),
                Frame(frozenInput, status: "running"),
                Frame(frozenInput, status: "error"),
                Frame(frozenInput, tool: "write"),
                Frame(frozenInput, kind: "other"),
                Frame(frozenInput, activityId: ""),
                Frame(frozenInput, metadata: new { diff = "unexpected" }),
                Frame(frozenInput, output: "Unexpected output"),
                Frame(frozenInput, outerMetadata: new { path = file }),
                Parse("""{"id":"offline-edit-deletion","type":"tool","tool":"edit","state":{"status":"completed","title":"edit","input":{"filePath":"src/index.ts","oldString":"old\n","oldString":"different\n","newString":""}}}"""),
                Parse("""{"id":"offline-edit-deletion","type":"tool","tool":"edit","state":{"status":"completed","title":"edit","input":{"filePath":"src/index.ts","oldString":"old\n","newString":"different","newString":""}}}"""),
                Parse("""{"id":"offline-edit-deletion","type":"tool","tool":"edit","state":{"status":"completed","title":"edit","input":{"filePath":"src/index.ts","oldString":"\uD800\n","newString":""}}}"""),
                Parse("""{"id":"different","id":"offline-edit-deletion","type":"tool","tool":"edit","state":{"status":"completed","title":"edit","input":{"filePath":"src/index.ts","oldString":"old\n","newString":""}}}"""),
                Parse("""{"id":"offline-edit-deletion","type":"tool","tool":"edit","state":{"status":"running","status":"completed","title":"edit","input":{"filePath":"src/index.ts","oldString":"old\n","newString":""}}}"""),
            };
            foreach (var raw in refused)
                Require(Project(raw).Detail is null,
                    "only the exact bounded complete deletion with explicitly empty new field gains inert literal disclosure");
            Console.WriteLine("Native OpenCode edit deletion refusals: explicit nonempty/missing values, malformed/control/oversized text, paths, duplicate/extra fields, metadata, wrong state and tool refused.");
            Console.WriteLine("Native OpenCode edit deletion accepted: frozen exact old LF and empty newString beats fallback, physical inert JSON disclosure and clipboard.");
        }
        finally { window.Close(); }

        JsonElement Frame(object input, string status = "completed", string tool = title, string kind = "tool",
            string activityId = id, object? metadata = null, string? output = null, object? outerMetadata = null)
        {
            var state = new Dictionary<string, object?> { ["status"] = status, ["title"] = title, ["input"] = input };
            if (metadata is not null) state["metadata"] = metadata;
            if (output is not null) state["output"] = output;
            var part = new Dictionary<string, object?> { ["id"] = activityId, ["type"] = kind, ["tool"] = tool, ["state"] = state };
            if (outerMetadata is not null) part["metadata"] = outerMetadata;
            return JsonSerializer.SerializeToElement(part);
        }
        static JsonElement Parse(string json)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        ProviderStreamEvent Project(JsonElement raw)
        {
            var before = raw.GetRawText();
            var result = (ProviderStreamEvent)projector.Invoke(null, [raw])!;
            Require(raw.GetRawText() == before && result.ChangedFiles is null && result.NativeFileChange is null &&
                result.CommandExitCode is null && result.SearchDisplay is null && !result.IsOwnedCodexRecordedEdit,
                "actual edit projector preserves raw original and supplies no file, command, search or recorded-edit authority");
            return result;
        }
        static string Literal(FindTextBlock block) => block.Text ??
            string.Concat(block.Inlines?.OfType<Run>().Select(run => run.Text) ?? []);
    }
}
