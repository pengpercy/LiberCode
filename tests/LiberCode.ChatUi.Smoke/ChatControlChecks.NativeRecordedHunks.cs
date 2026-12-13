using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen toolCallDiff.test.ts:24. Neither side of the recorded change exists on disk.
    internal static void NativeRecordedHunks()
    {
        const string file = "old.ts";
        const string hunk = "@@ -1 +1 @@\n-before\n+after\n";
        var root = Path.Combine(Path.GetTempPath(), "absent-workspace-" + Guid.NewGuid().ToString("N"));
        var project = typeof(CodexCliDriver).GetMethod("ProjectNotification", BindingFlags.Static | BindingFlags.NonPublic)!;
        var observe = typeof(ChatTurnViewModel).GetMethod("ObserveRecordedEdit", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var projection = new ToolActivityProjection();
        var activities = new List<TurnActivityItem>();
        var initial = Notify(hunk, null);
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture", "Fixture", "Recorded update", Selection);
        engine.AppendTurn(thread.ThreadId, "Review", "Done", Selection, activities, workLog: MakeWork(0));
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var turn = vm.ActiveTurns.Single();
        var row = turn.VisibleActivities.Single();
        observe.Invoke(turn, [projection, initial, root]);
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 920, Height = 810, Content = timeline };
        window.Show();
        try
        {
            Pump(250);
            if (!turn.ShowWorkDetails) Click(window, VisibleWorkHeader(timeline), settleMs: 330);
            var step = timeline.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible &&
                x.Classes.Contains("workStep") && ReferenceEquals(x.DataContext, row));
            Click(window, step, settleMs: 330);
            Require(row.ShowActivityDetails && row.File is null, "the actual update row expanded without a file action");
            Check("old.ts");
            Refresh(hunk, "new.ts");
            Check("new.ts");
            Refresh(hunk, Path.Combine(root, "new file.ts"));
            Check("new file.ts");

            foreach (var invalid in new[] { "@@ -1 +1 @@\n-before\n", hunk + "+extra\n", hunk + "… output truncated for transport",
                hunk + "@@ -2 +2 @@\n", hunk + "diff --git a/x b/x\n", "ordinary output" })
            {
                Refresh(invalid, "new.ts");
                Require(VisiblePatch() is null && !row.HasDiff, "an invalid or incomplete hunk cannot leave a patch or counts");
            }
            foreach (var invalid in new[] { "../outside.ts", "https://example.invalid/new.ts", "new\nfile.ts", "" })
            {
                Refresh(hunk, invalid);
                Require(VisiblePatch() is null && !row.HasDiff, "an invalid rename must not silently become an in-place edit");
            }
            Refresh(hunk, "new.ts");
            Check("new.ts");
            Refresh(hunk, "new.ts", "declined");
            Require(VisiblePatch() is null && !row.HasDiff, "a declined completion clears a previously recorded update");
            var stored = engine.GetThread(thread.ThreadId)!.Turns.Single();
            Require(stored.Activities is [{ CommandOutput: null, Detail: file, ChangedFiles: [file] }] &&
                stored.ReferencedFiles.Count == 0 && row.File is null && vm.OpenFiles.Count == 0 &&
                vm.ComposerText.Length == 0 && !Directory.Exists(root),
                "neither the patch nor its rename creates a history payload, file capability, checkout or draft");

            FindTextBlock? VisiblePatch() => timeline.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(x =>
                x.IsEffectivelyVisible && x.Classes.Contains("recordedEditPatch"));

            void Check(string destination)
            {
                var patch = VisiblePatch();
                Require(patch is { Bounds.Height: > 0, Text.Length: > 0 },
                    "a completed Codex update must expose its recorded hunk in the expanded step");
                var expected = $"diff --git \"a/old.ts\" \"b/{destination}\"\n--- \"a/old.ts\"\n+++ \"b/{destination}\"\n" + hunk;
                Require(patch!.Text == expected && UnifiedDiffParser.Parse(patch.Text!) is
                    [{ Prefix: "-", Content: "before" }, { Prefix: "+", Content: "after" }],
                    "exactly one recorded file shows the original side, correct destination and both source lines");
                var labels = step.GetVisualDescendants().OfType<TextBlock>().Where(x => x.IsEffectivelyVisible)
                    .Select(x => x.Text).ToArray();
                Require(labels.Contains("+1") && labels.Contains("-1"), "one addition and one removal are visible");
            }

            void Refresh(string content, string? destination, string status = "completed")
            {
                observe.Invoke(turn, [projection, Notify(content, destination, status), root]);
                Pump(85);
            }
        }
        finally { window.Close(); }

        ProviderStreamEvent Notify(string content, string? destination, string status = "completed")
        {
            var target = destination is null ? "null" : $"\"{JsonEncodedText.Encode(destination)}\"";
            using var body = JsonDocument.Parse($$"""
                {"threadId":"local","turnId":"one","item":{"id":"update","type":"fileChange","status":"{{status}}",
                  "changes":[{"path":"old.ts","kind":{"type":"update","move_path":{{target}} },"diff":"{{JsonEncodedText.Encode(content)}}"}] } }
                """);
            var evt = (ProviderStreamEvent)project.Invoke(null, ["item/completed", body.RootElement, new HashSet<string>()])!;
            Require(evt is { Activity: ActivityKind.FileEdit, ChangedFiles: [file], Detail: null } && evt.Text == file,
                "the real adapter retains its ordinary path without putting the hunk in the activity output");
            projection.Apply(activities, new("local-file", ActivityKind.FileEdit, file, evt.Text, Time,
                CommandOutput: evt.Detail, ChangedFiles: evt.ChangedFiles), evt.ActivityId, evt.ToolName, completed: true);
            return evt;
        }
    }
}
