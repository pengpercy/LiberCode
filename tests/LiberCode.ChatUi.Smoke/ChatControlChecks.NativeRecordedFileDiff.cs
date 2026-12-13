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
    // Frozen toolCallDiff.test.ts:44. Replay local notifications, never invoke
    // a driver, touch the checkout, or grant a file reference.
    internal static void NativeRecordedFileDiff()
    {
        const string file = "file with spaces.ts";
        var root = Path.Combine(Path.GetTempPath(), "absent-workspace-" + Guid.NewGuid().ToString("N"));
        var project = typeof(CodexCliDriver).GetMethod("ProjectNotification", BindingFlags.Static | BindingFlags.NonPublic)!;
        var observe = typeof(ChatTurnViewModel).GetMethod("ObserveRecordedEdit", BindingFlags.Instance | BindingFlags.NonPublic)!;
        string[] matrix =
        [
            "first\nsecond", "@@ -0,0 +1 @@\n+content\n", "@@ -1 +0,0 @@\n-content\n",
            "first\nsecond\n", "--- notes\nsecond\n", "diff --git notes\nsecond\n",
            "--- a/embedded.ts\n+++ b/embedded.ts\n@@ -1 +1 @@\n-before\n+after\n",
            "diff --git a/embedded.ts b/embedded.ts\n--- a/embedded.ts\n+++ b/embedded.ts\n@@ -1 +1 @@\n-before\n+after\n",
            "", "\n", "末尾\r\n\r\n", "one\n\nthree"
        ];
        foreach (var operation in new[] { "add", "delete" })
        {
            var adding = operation == "add";
            var projection = new ToolActivityProjection();
            var activities = new List<TurnActivityItem>();
            var initial = Notify(matrix[0]);
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("fixture", "Fixture", "Recorded file", Selection);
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
                Require(row.ShowActivityDetails && row.File is null, "the real received edit opens without a file action");

                foreach (var content in matrix)
                {
                    if (content != matrix[0]) Refresh(content);
                    var patch = VisiblePatch();
                    Require(patch is { Bounds.Height: > 0, Text.Length: > 0 },
                        $"a completed Codex {operation} must expose the recorded whole-file patch in the opened step");
                    var text = patch!.Text!;
                    var header = "diff --git \"a/file with spaces.ts\" \"b/file with spaces.ts\"\n" +
                        (adding ? "--- /dev/null\n+++ \"b/file with spaces.ts\"\n" : "--- \"a/file with spaces.ts\"\n+++ /dev/null\n");
                    var count = content.Count(c => c == '\n') + (content.Length == 0 || content.EndsWith('\n') ? 0 : 1);
                    var range = adding ? $"-0,0 +1,{count}" : $"-1,{count} +0,0";
                    var prefix = adding ? "+" : "-";
                    var expected = header;
                    if (count > 0)
                    {
                        expected += $"@@ {range} @@\n";
                        foreach (var line in content.Split('\n').Take(count)) expected += prefix + line + "\n";
                        if (!content.EndsWith('\n')) expected += "\\ No newline at end of file\n";
                    }
                    var parsed = UnifiedDiffParser.Parse(text);
                    Require(text == expected && parsed.Count == count && parsed.All(line => line.Prefix == prefix),
                        "embedded headers remain literal, missing final LF is explicit, empty files have no invented source line");
                    var badges = step.GetVisualDescendants().OfType<TextBlock>().Where(b => b.IsEffectivelyVisible)
                        .Select(b => b.Text).ToArray();
                    Require(badges.Contains($"+{(adding ? count : 0)}") && badges.Contains($"-{(adding ? 0 : count)}"),
                        "the visible native badges agree with the parsed lines");
                }
                foreach (var invalid in new[] { "a\0b", "a\u001bb", "x\n… output truncated for transport",
                    new string('x', 16385), new string('\n', 161) })
                {
                    Refresh(invalid);
                    Require(VisiblePatch() is null && !row.HasDiff, "binary, cut and excessive bodies leave no stale preview");
                }
                Refresh(matrix[0]);
                Require(VisiblePatch() is not null, "a later complete snapshot restores the diff");
                Refresh(matrix[0], "declined");
                Require(VisiblePatch() is null && !row.HasDiff, "a declined result cannot retain the preceding successful patch");
                var stored = engine.GetThread(thread.ThreadId)!.Turns.Single();
                Require(stored.Activities is [{ CommandOutput: null, Detail: file }] && stored.ReferencedFiles.Count == 0 &&
                    row.File is null && vm.ComposerText.Length == 0 && !Directory.Exists(root),
                    "no source payload, file capability, draft, or filesystem entry was created");

                FindTextBlock? VisiblePatch() => timeline.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(x =>
                    x.IsEffectivelyVisible && x.Classes.Contains("recordedEditPatch"));

                void Refresh(string content, string status = "completed")
                {
                    observe.Invoke(turn, [projection, Notify(content, status), root]);
                    Pump(70);
                }
            }
            finally { window.Close(); }

            ProviderStreamEvent Notify(string content, string status = "completed")
            {
                using var body = JsonDocument.Parse($$"""
                    {"threadId":"local","turnId":"one","item":{"id":"native-edit","type":"fileChange","status":"{{status}}",
                      "changes":[{"path":"{{file}}","kind":{"type":"{{operation}}"},"diff":"{{JsonEncodedText.Encode(content)}}"}] } }
                    """);
                var evt = (ProviderStreamEvent)project.Invoke(null, ["item/completed", body.RootElement, new HashSet<string>()])!;
                Require(evt is { Activity: ActivityKind.FileEdit, ChangedFiles: [file], Detail: null } && evt.Text == file,
                    "the adapter retains the exact path and does not route file contents into ordinary tool output");
                projection.Apply(activities, new("local-file", ActivityKind.FileEdit, file, evt.Text, Time,
                    CommandOutput: evt.Detail, ChangedFiles: evt.ChangedFiles), evt.ActivityId, evt.ToolName, completed: true);
                return evt;
            }
        }
    }
}
