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
    // Frozen toolCallDiff.test.ts:6. Project received data only; no driver, command or file action.
    internal static void NativeRecordedEditDiff()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-snippet-display-");
        try
        {
            var file = Path.Combine(directory.FullName, "src", "file with spaces.ts");
            const string before = "  validateRetries();\n  return options;";
            const string after = "  validateRetries();\n  validateAllowance();\n  return options;";
            Check("completed", after, true);
            Check("cancelled", after, false);
            Check("completed", after + "\n… output truncated for transport", false);
            Require(!directory.EnumerateFileSystemInfos().Any(), "the snippet view never materializes or edits a source file");

            void Check(string status, string result, bool expected)
            {
                static string Json(string text) => JsonEncodedText.Encode(text).ToString();
                var payload = $$"""{"file_path":"{{Json(file)}}","old_string":"{{Json(before)}}","new_string":"{{Json(result)}}"}""";
                using var document = JsonDocument.Parse($$"""{"kind":"toolCall","tool":"edit","status":"{{status}}","args":"{{Json(payload)}}"}""");
                var evt = (ProviderStreamEvent)typeof(ProviderSetup).GetMethod("PresentMuseItem",
                    BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [document.RootElement, "fixture-edit"])!;
                Require(evt.Activity == ActivityKind.FileEdit && evt.ChangedFiles is [var recorded] && recorded == file,
                    "the native adapter recognizes the exact offline edit activity");
                var projection = new ToolActivityProjection();
                var rows = new List<TurnActivityItem>();
                projection.Apply(rows, new("local-tool", ActivityKind.FileEdit, file, evt.Text, Time,
                    CommandOutput: evt.Detail, ChangedFiles: evt.ChangedFiles), evt.ActivityId, evt.ToolName, completed: true);
                var engine = new InMemoryOrchestrationEngine();
                var thread = engine.CreateThread("fixture", "Fixture", "Edit activity", Selection);
                engine.AppendTurn(thread.ThreadId, "Inspect", "Result", Selection, rows, workLog: MakeWork(0));
                var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
                var turn = vm.ActiveTurns.Single();
                var row = turn.VisibleActivities.Single();
                // The old UI still receives the same ordinary activity, but has
                // no projection for the independently supplied native edit data.
                typeof(ChatTurnViewModel).GetMethod("ObserveRecordedEdit", BindingFlags.Instance | BindingFlags.NonPublic)?
                    .Invoke(turn, [projection, evt, directory.FullName]);
                var timeline = new MessagesTimeline { DataContext = vm };
                var window = new Window { Width = 920, Height = 810, Content = timeline };
                window.Show();
                try
                {
                    Pump(250);
                    if (!turn.ShowWorkDetails) Click(window, VisibleWorkHeader(timeline), settleMs: 330);
                    var edit = timeline.GetVisualDescendants().OfType<Button>().Single(x =>
                        x.IsEffectivelyVisible && x.Classes.Contains("workStep") && ReferenceEquals(x.DataContext, row));
                    Click(window, edit, settleMs: 330);
                    Require(row.ShowActivityDetails && row.File is null, "the real edit step opened without file authority");
                    var patch = timeline.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(x =>
                        x.IsEffectivelyVisible && x.Classes.Contains("recordedEditPatch"));
                    if (expected)
                    {
                        Require(patch is { Bounds.Height: > 0 }, "a completed edit exposes its before/after diff in the opened activity");
                        Require(patch!.Text is { } text &&
                            text.StartsWith("--- a/src/file with spaces.ts\n+++ b/src/file with spaces.ts\n", StringComparison.Ordinal) &&
                            text.Contains("\n   validateRetries();\n+  validateAllowance();\n   return options;", StringComparison.Ordinal) &&
                            !text.Contains(directory.FullName, StringComparison.Ordinal),
                            "the native patch preserves context and the precise relative path including spaces");
                        var labels = edit.GetVisualDescendants().OfType<TextBlock>().Where(x => x.IsEffectivelyVisible)
                            .Select(x => x.Text).ToArray();
                        Require(labels.Contains("+1") && labels.Contains("-0"), "the actual row counts one insertion and no deletions");
                    }
                    else Require(patch is null && !row.HasDiff, "cancelled and truncated snippets never imply a completed change");
                    var stored = engine.GetThread(thread.ThreadId)!.Turns.Single();
                    Require(stored.Activities.Single().CommandOutput is null && stored.ReferencedFiles.Count == 0 &&
                        stored.Activities.Single().Detail == file && vm.ComposerText.Length == 0,
                        "the preview creates neither a new stored payload, an authorized reference nor a draft");
                }
                finally { window.Close(); }
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
