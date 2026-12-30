using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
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
    // Frozen provider-opencode/toolItems.test.ts:83 simple-add captured
    // metadata. Only passive literal native output, not file-change authority.
    internal static void NativeOpenCodeSimpleAddPatch(bool emptyCompanion = false)
    {
        const string firstPath = "/workspace/first.txt", secondPath = "/workspace/second.txt";
        const string firstInput = "*** Add File: first.txt\n+first", secondInput = "*** Add File: second.txt\n+second";
        const string title = "apply_patch";
        var separator = new string('=', 67);
        string Patch(string path, string body) =>
            $"Index: {path}\n{separator}\n--- {path}\n+++ {path}\n@@ -0,0 +1,1 @@\n+{body}\n";
        var first = Patch(firstPath, "first");
        var second = Patch(secondPath, "second");
        var lone = first + "\n";
        var multi = first + "\n" + second + "\n";
        var loneFiles = new[] { new { filePath = firstPath, type = "add" } };
        var multiFiles = new[] { new { filePath = firstPath, type = "add" }, new { filePath = secondPath, type = "add" } };
        var projector = typeof(ProviderStreamEvent).Assembly.GetType("LiberCode.Providers.OpenCodeServerTurn", throwOnError: true)!
            .GetMethod("ProjectToolActivity", BindingFlags.Static | BindingFlags.NonPublic)!;

        JsonElement Frame(string input, object metadata, string status = "completed", string tool = title, string kind = "tool") =>
            JsonSerializer.SerializeToElement(new
            {
                id = "offline-add-patch", type = kind, tool,
                state = new { status, title, input = new { patchText = input }, output = "Success. Updated the following files", metadata }
            });
        ProviderStreamEvent Project(JsonElement raw)
        {
            var original = raw.GetRawText();
            var result = (ProviderStreamEvent)projector.Invoke(null, [raw])!;
            Require(raw.GetRawText() == original && result.ChangedFiles is null && result.NativeFileChange is null &&
                result.CommandExitCode is null && result.SearchDisplay is null && !result.IsOwnedCodexRecordedEdit,
                "actual literal OpenCode projector leaves original frame and all file, command, and recorded-edit authority absent");
            return result;
        }
        var singleFrame = Frame(firstInput, new { diff = lone, files = loneFiles });
        var multiFrame = Frame(firstInput + "\n" + secondInput, new { diff = multi, files = multiFiles });
        if (emptyCompanion)
        {
            // Frozen toolCallDiff.test.ts:167 first all-add vector, reusing
            // the existing strictly literal native completed metadata model.
            const string newPath = "/w/new.txt", emptyPath = "/w/empty.txt";
            const string newInput = "*** Add File: new.txt\n+new", emptyInput = "*** Add File: empty.txt";
            var newDiff = Patch(newPath, "new") + "\n";
            var emptyDiff = $"Index: {emptyPath}\n{separator}\n--- {emptyPath}\n+++ {emptyPath}\n\n";
            var expected = newDiff + emptyDiff;
            var input = newInput + "\n" + emptyInput;
            var exactFiles = new[] { new { filePath = newPath, type = "add" }, new { filePath = emptyPath, type = "add" } };
            var emptyFiles = new[] { new { filePath = emptyPath, type = "add" } };
            Show(Frame(input, new { diff = expected, files = exactFiles }), expected, "empty-companion");
            Require(Project(Frame("*** Begin Patch\n" + input + "\n*** End Patch\n",
                new { diff = expected, files = exactFiles })).Detail == expected,
                "canonical wrapped input agrees with the exact zero-body final add");
            var refused = new[]
            {
                Frame(emptyInput, new { diff = emptyDiff, files = emptyFiles }),
                Frame(emptyInput + "\n" + newInput, new { diff = emptyDiff + newDiff, files = exactFiles.Reverse().ToArray() }),
                Frame(input + "\n+", new { diff = expected, files = exactFiles }),
                Frame(input + "\n+nonempty", new { diff = expected, files = exactFiles }),
                Frame(input + "\n\n", new { diff = expected, files = exactFiles }),
                Frame(input, new { diff = newDiff[..^1] + emptyDiff, files = exactFiles }),
                Frame(input, new { diff = newDiff + "\n" + emptyDiff, files = exactFiles }),
                Frame(input, new { diff = expected[..^1], files = exactFiles }),
                Frame(input, new { diff = expected + "\n", files = exactFiles }),
                Frame(input, new { diff = expected.Replace("+++ " + emptyPath, "+++ /w/e", StringComparison.Ordinal), files = exactFiles }),
                Frame(input, new { diff = expected.Replace("+++ " + emptyPath + "\n", "", StringComparison.Ordinal), files = exactFiles }),
                Frame(input, new { diff = expected + "@@ -0,0 +1,1 @@\n+new\n", files = exactFiles }),
                Frame(input, new { diff = newDiff + emptyDiff[..^1] + "@@ -0,0 +1,0 @@\n", files = exactFiles }),
                Frame(input, new { diff = expected, files = new[] { exactFiles[0], new { filePath = emptyPath, type = "move" } } }),
                Frame(input, new { diff = expected, files = exactFiles.Reverse().ToArray() }),
                Frame(input + "\n*** Add File: third.txt", new { diff = expected, files = exactFiles }),
                Frame(input.Replace("empty.txt", "nested/empty.txt", StringComparison.Ordinal), new { diff = expected, files = exactFiles }),
                Frame(input, new { diff = expected, files = exactFiles }, status: "running"),
            };
            foreach (var raw in refused)
                Require(Project(raw).Detail is null,
                    "empty companion must be exact, final, zero-body, completed and fully canonical; contradictory or truncated data is refused");
            Console.WriteLine("Native OpenCode empty companion refused: lone/first empty, contradictory input body, separator/truncated/extra headers, mismatched metadata, mixed/wrong status.");
            Console.WriteLine("Native OpenCode frozen empty companion accepted: exact nonempty and final header-only literal Index sections, physical work-log disclosure and copy, no authority.");
            return;
        }
        Show(singleFrame, lone, "single");
        Show(multiFrame, multi, "multi");
        Require(Project(Frame("*** Begin Patch\n" + firstInput + "\n*** End Patch\n", new { diff = lone, files = loneFiles })).Detail == lone,
            "canonical same simple-add wrapper returns only observed literal metadata text");

        // Actual projector boundary: no invented missing diff, mixed edits,
        // move/unknown metadata, incomplete headers/body, or inferred paths.
        var bad = new[]
        {
            Frame(firstInput, new { files = loneFiles }),
            Frame(firstInput, new { diff = "", files = loneFiles }),
            Frame(firstInput, new { diff = lone, files = Array.Empty<object>() }),
            Frame(firstInput, new { diff = multi, files = loneFiles }),
            Frame(firstInput, new { diff = lone, files = multiFiles }),
            Frame(firstInput, new { diff = lone, files = new[] { new { filePath = firstPath, type = "update" } } }),
            Frame(firstInput, new { diff = lone, files = new[] { new { filePath = firstPath, type = "move" } } }),
            Frame(firstInput, new { diff = lone, files = new[] { new { filePath = firstPath, type = "add", movePath = secondPath } } }),
            Frame(firstInput, new { diff = lone, files = new[] { new { filePath = firstPath, type = "add" }, new { filePath = firstPath, type = "add" } } }),
            Frame(firstInput + "\n" + firstInput, new { diff = first + "\n" + Patch("/else/first.txt", "first") + "\n",
                files = new[] { new { filePath = firstPath, type = "add" }, new { filePath = "/else/first.txt", type = "add" } } }),
            Frame(firstInput, new { diff = lone, files = loneFiles, extra = "not the captured metadata" }),
            Frame(firstInput, new { diff = lone.Replace(firstPath, "/workspace/../first.txt", StringComparison.Ordinal),
                files = new[] { new { filePath = "/workspace/../first.txt", type = "add" } } }),
            Frame(firstInput.Replace("first.txt", "nested/first.txt", StringComparison.Ordinal), new { diff = lone, files = loneFiles }),
            Frame(firstInput.Replace("+first", "+different", StringComparison.Ordinal), new { diff = lone, files = loneFiles }),
            Frame(firstInput, new { diff = lone.Replace("@@ -0,0 +1,1 @@", "@@ -0,0 +1,2 @@", StringComparison.Ordinal), files = loneFiles }),
            Frame(firstInput, new { diff = lone.Replace("@@ -0,0 +1,1 @@", "@@ -0,0 +1,2147483648 @@", StringComparison.Ordinal), files = loneFiles }),
            Frame(firstInput + "\n\n", new { diff = lone, files = loneFiles }),
            Frame(firstInput, new { diff = lone.Replace("--- " + firstPath, "--- " + secondPath, StringComparison.Ordinal), files = loneFiles }),
            Frame(firstInput, new { diff = lone.Replace("+first", "-first", StringComparison.Ordinal), files = loneFiles }),
            Frame(firstInput, new { diff = lone.TrimEnd('\n'), files = loneFiles }),
            Frame(firstInput, new { diff = first[..first.IndexOf("+++", StringComparison.Ordinal)], files = loneFiles }),
            Frame(firstInput, new { diff = lone + "Index: " + secondPath + "\n", files = loneFiles }),
            Frame(firstInput + "\n*** Delete File: second.txt", new { diff = lone, files = loneFiles }),
            Frame(firstInput, new { diff = lone.Replace("first\n", "\u202efirst\n", StringComparison.Ordinal), files = loneFiles }),
            Frame(firstInput, new { diff = lone.Replace("first\n", "\u001bfirst\n", StringComparison.Ordinal), files = loneFiles }),
            Frame(firstInput, new { diff = first + new string('x', TimelineToolOutput.MaximumCharacters), files = loneFiles }),
            Frame(firstInput, new { diff = lone, files = loneFiles }, status: "running"),
            Frame(firstInput, new { diff = lone, files = loneFiles }, status: "error"),
            Frame(firstInput, new { diff = lone, files = loneFiles }, tool: "Apply_Patch"),
            Frame(firstInput, new { diff = lone, files = loneFiles }, tool: "edit"),
            Frame(firstInput, new { diff = lone, files = loneFiles }, kind: "text"),
        };
        foreach (var raw in bad)
            Require(Project(raw).Detail is null, "unsupported, contradictory, malformed, incomplete or unsafe observed patch is refused");
        var duplicateJson = singleFrame.GetRawText().Replace("\"metadata\":{", "\"metadata\":{\"diff\":\"duplicate\",", StringComparison.Ordinal);
        Require(duplicateJson != singleFrame.GetRawText(), "duplicate metadata key fixture actually constructed");
        using (var duplicate = JsonDocument.Parse(duplicateJson))
            Require(Project(duplicate.RootElement).Detail is null, "duplicate metadata owner is refused without interpretation");
        using (var malformedUnicode = JsonDocument.Parse("""{"id":"offline-add-patch","type":"tool","tool":"apply_patch","state":{"status":"completed","title":"apply_patch","input":{"patchText":"*** Add File: first.txt\n+first"},"metadata":{"diff":"\uD800","files":[{"filePath":"/workspace/first.txt","type":"add"}]}}}"""))
            Require(Project(malformedUnicode.RootElement).Detail is null, "invalid escaped Unicode in observed metadata is refused without replacement");
        Console.WriteLine("Native OpenCode simple add patch refusal: no missing, mixed/move, mismatched, malformed, truncated, oversized, duplicate, control, wrong-state or wrong-tool projection.");
        Console.WriteLine("Native OpenCode simple add patch accepted: exact captured single and multi literal Index output retained on actual owned work-log rows and physical clipboard, with no file authority.");

        void Show(JsonElement raw, string expected, string vector)
        {
            var evt = Project(raw);
            Require(evt is { Kind: ProviderStreamEventKind.ToolCallCompleted, ActivityId: "offline-add-patch",
                ToolName: title, Text: title, ToolFailed: false } &&
                (evt.Activity ?? ToolActivityProjection.Classify(evt.ToolName)) == ActivityKind.FileEdit,
                "exact synthetic native completed apply_patch reaches actual provider projector and existing FileEdit classification");
            var incoming = new TurnActivityItem("patch-completed", ActivityKind.FileEdit, title, "", Time,
                CommandOutput: TimelineToolOutput.RetainTail(evt.Detail), Lifecycle: TurnActivityLifecycle.Completed);
            var items = new List<TurnActivityItem>();
            var projection = new ToolActivityProjection();
            projection.Apply(items, new TurnActivityItem("same-patch-row", ActivityKind.FileEdit, title, "", Time,
                Lifecycle: TurnActivityLifecycle.Running), evt.ActivityId, evt.ToolName, completed: false);
            projection.Apply(items, incoming, evt.ActivityId, evt.ToolName, completed: true);
            Require(items is [{ Id: "same-patch-row", Kind: ActivityKind.FileEdit, Lifecycle: TurnActivityLifecycle.Completed }],
                "actual keyed completion retains the exact original native patch row");
            var bytes = JsonSerializer.Serialize(items[0], LiberCodeJsonContext.Default.TurnActivityItem);
            var restored = JsonSerializer.Deserialize(bytes, LiberCodeJsonContext.Default.TurnActivityItem)!;
            Require(restored.CommandOutput == evt.Detail && restored.ChangedFiles is null &&
                raw.GetProperty("state").GetProperty("metadata").GetProperty("diff").GetString() == expected,
                "native inert row history roundtrip retains actual projection and original metadata unchanged");
            var saved = new ModelSelection("opencode-fixture", ProviderDriverKind.OpenCode, "offline", "");
            var turn = new ChatTurnViewModel(new ChatTurnRecord("offline-patch-display", "Local prompt", "Local completed reply",
                "Fixture", "Offline", "", Time, [restored], [], Execution: new(saved, null, null), WorkLog: MakeWork(0)));
            var work = new TurnWorkLogView { DataContext = turn };
            var window = new Window { Width = 1000, Height = 780, Content = new StackPanel { Children = { work } } };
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
                    control.DataContext is TurnActivityViewModel { Item.Id: "same-patch-row", Item.Title: title,
                        Item.Kind: ActivityKind.FileEdit, Item.Lifecycle: TurnActivityLifecycle.Completed, HasFile: false,
                        HasRecordedEdit: false, HasChangedFiles: false };
                Button? Step() => work.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.Classes.Contains("workStep") && Owned(button));
                Border? StaticRow() => work.GetVisualDescendants().OfType<Border>()
                    .SingleOrDefault(border => border.Classes.Contains("workStatic") && Owned(border));
                WaitFor(() => Step() is not null || StaticRow() is not null,
                    "actual native completed patch row mounted under its exact owner, without file or recorded-edit authority");
                if (vector == "single")
                    Console.WriteLine("Native OpenCode simple add patch preflight: actual completed same keyed native patch row, known exact metadata and no file authority.");
                if (vector == "empty-companion")
                {
                    Console.WriteLine("Native OpenCode empty companion preflight: actual same keyed completed inert patch row and exact frozen metadata retained without file authority.");
                    if (Step() is null && evt.Detail is null)
                        Console.WriteLine("Native OpenCode empty companion OLD red: mounted completed patch row lacks output disclosure for exact canonical final empty header.");
                    Require(Step() is not null && evt.Detail == expected,
                        "native OpenCode empty companion red: preserve exact literal nonempty and final zero-body Index sections");
                }
                else
                {
                    if (Step() is null && evt.Detail is null)
                        Console.WriteLine("Native OpenCode simple add patch old outcome: actual completed native apply_patch row has no output disclosure despite complete captured metadata.");
                    Require(Step() is not null && evt.Detail == expected,
                        "native OpenCode simple add patch red: completed captured simple-add patch must appear as exact literal work-log output");
                }
                var step = Step()!;
                var owner = (TurnActivityViewModel)step.DataContext!;
                Click(window, step, 220);
                var show = work.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("workOutput") && ReferenceEquals(button.DataContext, owner));
                FindTextBlock? block = null;
                WaitFor(() => (block = work.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(text =>
                    text.IsEffectivelyVisible && text.Bounds.Height > 0 && ReferenceEquals(text.DataContext, owner) &&
                    text.WorkLogOutput == expected && text.Text == expected)) is not null,
                    "actual same native patch output control visibly retains every original Index header and byte of literal body text");
                Require(show.DataContext is TurnActivityViewModel { Item.Id: "same-patch-row", IsOutputExpanded: true } &&
                    owner.Item.CommandOutput == expected && owner.File is null && !owner.HasRecordedEdit && !owner.HasChangedFiles &&
                    !work.GetVisualDescendants().OfType<InlineFileChip>().Any(chip => chip.IsEffectivelyVisible),
                    "actual work-log text is inert, with no file or recorded-edit route");
                var output = block!;
                var clipboard = window.Clipboard!;
                clipboard.SetTextAsync("offline-clipboard-sentinel").GetAwaiter().GetResult();
                output.BringIntoView();
                Point? pointer = null;
                WaitFor(() =>
                {
                    foreach (var y in new[] { 8d, 24d, 40d, output.Bounds.Height / 2 })
                    {
                        if (output.TranslatePoint(new Point(output.Padding.Left + 8, y), window) is not { } point ||
                            window.InputHitTest(point) is not Visual hit || !(ReferenceEquals(hit, output) || output.IsVisualAncestorOf(hit)))
                            continue;
                        pointer = point; return true;
                    }
                    return false;
                }, "actual mounted literal output owns a physical pointer in its viewport");
                var at = pointer!.Value;
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
                WaitFor(() => output.IsFocused, "actual literal work-log control owns keyboard focus");
                window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                WaitFor(() => output.SelectedText == expected, "physical Select All selects exact original literal output including terminal newline");
                window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
                window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
                WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expected,
                    "actual physical clipboard copy transfers exact captured patch output as text only");
                Click(window, show);
                WaitFor(() => !owner.IsOutputExpanded && !output.IsEffectivelyVisible, "physical disclosure closes same inert patch text");
                Click(window, show);
                WaitFor(() => owner.IsOutputExpanded && work.GetVisualDescendants().OfType<FindTextBlock>().Any(text =>
                    text.IsEffectivelyVisible && ReferenceEquals(text.DataContext, owner) && text.Text == expected),
                    "physical disclosure reopens original exact patch on same activity owner");
                Console.WriteLine($"Native OpenCode simple add patch {vector}: exact mounted inert literal, physical clipboard and disclosure preserved.");
            }
            finally { window.Close(); }
        }
    }
}
