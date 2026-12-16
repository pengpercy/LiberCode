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
    // Frozen toolCallDiff.test.ts:81–105 (529b5c962adbb427).
    // Replay actual completed provider events into the native recorded worklog.
    internal static void NativeRecordedTruncatedEdit()
    {
        const string suffix = "\n… output truncated for transport";
        const string file = "a.ts";
        const string sentinel = "staged and source state belong to the user";
        var fixture = Directory.CreateTempSubdirectory("libercode-recorded-truncated-edit-");
        try
        {
            var source = Path.Combine(fixture.FullName, file);
            File.WriteAllText(source, sentinel);
            Check("added", CodexAdd("first\nsecond" + suffix), null, null,
                [new ParsedDiffLine("1", "+", "first"), new ParsedDiffLine("2", "+", "second")]);
            Check("after", MuseEdit(null, "content" + suffix), null, "content", null);
            Check("edit", MuseEdit("before" + suffix, "after"), "before", "after", null);
            Require(File.ReadAllText(source) == sentinel && fixture.EnumerateFileSystemInfos().Select(item => item.Name).SequenceEqual([file]),
                "read-only replay does not touch the checkout source bytes or create a file, index or staging state");

            void Check(string id, ProviderStreamEvent evt, string? before, string? after, ParsedDiffLine[]? recordedLines)
            {
                Require(evt is { Kind: ProviderStreamEventKind.ToolCallCompleted, Activity: ActivityKind.FileEdit,
                    ToolFailed: false, ChangedFiles: [file], Detail: null },
                    "the real adapter recognizes the completed provider record without forwarding stored source content");
                var projection = new ToolActivityProjection();
                var rows = new List<TurnActivityItem>();
                // The current path-binding check must run before this result
                // changes the activity row. Old baseline only has the ordinary projection.
                var canBind = typeof(ToolActivityProjection).GetMethod("CanBindFirstFileCompletion");
                var ownsFirstCompletion = canBind?.Invoke(projection, [rows, evt.ActivityId, file]) is not false;
                Require(ownsFirstCompletion, "the exact original provider ID has not already completed in this owner");
                projection.Apply(rows, new("owned-" + id, ActivityKind.FileEdit, file, evt.Text, Time,
                    CommandOutput: evt.Detail, ChangedFiles: evt.ChangedFiles), evt.ActivityId, evt.ToolName, completed: true);
                var engine = new InMemoryOrchestrationEngine();
                var thread = engine.CreateThread("fixture", "Fixture", "Recorded truncation", Selection);
                var peer = engine.CreateThread("fixture", "Fixture", "Independent conversation", Selection);
                engine.AppendTurn(thread.ThreadId, "Review", "Complete", Selection, rows, workLog: MakeWork(0));
                var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
                var turn = vm.ActiveTurns.Single();
                var row = turn.VisibleActivities.Single();
                const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                var observe = typeof(ChatTurnViewModel).GetMethod("ObserveOwnedRecordedEdit", hidden) ??
                    typeof(ChatTurnViewModel).GetMethod("ObserveRecordedEdit", hidden)!;
                void Observe(ProviderStreamEvent item, bool allow) => observe.Invoke(turn,
                    observe.GetParameters().Length == 4 ? [projection, item, fixture.FullName, allow] :
                        [projection, item, fixture.FullName]);
                var timeline = new MessagesTimeline { DataContext = vm };
                var window = new Window { Width = 920, Height = 810, Content = timeline };
                window.Show();
                try
                {
                    Pump(245);
                    if (!turn.ShowWorkDetails) Click(window, VisibleWorkHeader(timeline), settleMs: 330);
                    var step = timeline.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible &&
                        x.Classes.Contains("workStep") && ReferenceEquals(x.DataContext, row));
                    Click(window, step, settleMs: 330);
                    Require(row.ShowActivityDetails && row.File is null, "the owned completed activity expands without granting a file route");

                    Observe(evt with { ChangedFiles = ["different.ts"] }, allow: true);
                    Pump(80);
                    Require(Visible("recordedEditTruncatedNotice") is null, "the wrong provider file cannot attach a preview to this activity");
                    Observe(evt, allow: false);
                    Pump(80);
                    Require(Visible("recordedEditTruncatedNotice") is null, "an unowned completion cannot introduce a truncated preview");
                    Observe(evt, allow: ownsFirstCompletion);
                    Pump(160);
                    var notice = Visible("recordedEditTruncatedNotice");
                    Require(notice is { Bounds.Height: > 0 },
                        "W1022 red: a completed provider record must show a mounted truncated preview-only indication.");
                    Require(evt.NativeFileChange is not null, "the adapter retains the typed record for this display only");
                    var noticeText = Text(notice);
                    Require(noticeText is not null &&
                        (noticeText.Contains("truncated", StringComparison.OrdinalIgnoreCase) ||
                         noticeText.Contains("截断", StringComparison.Ordinal)),
                        "the real activity labels the content as truncated rather than presenting a normal diff");
                    var patch = Text(Visible("recordedEditTruncatedPatch"));
                    var beforeText = Text(Visible("recordedEditTruncatedBefore"));
                    var afterText = Text(Visible("recordedEditTruncatedAfter"));
                    if (recordedLines is not null)
                    {
                        Require(patch is not null && !patch.Contains("output truncated", StringComparison.Ordinal) &&
                            UnifiedDiffParser.Parse(patch).SequenceEqual(recordedLines) && beforeText is null && afterText is null,
                            "only the two prefixed added rows render in the read-only preview");
                    }
                    else Require(patch is null && beforeText == before && afterText == after,
                        "raw recorded fragments are shown separately without fabricating a patch");
                    var labels = timeline.GetVisualDescendants().OfType<TextBlock>()
                        .Where(element => element.IsEffectivelyVisible).Select(element => element.Text).ToArray();
                    Require(labels.Any(label => label is "Recorded content before" or "记录的原内容") == (before is not null) &&
                        labels.Any(label => label is "Recorded content after" or "记录的更新后内容") == (after is not null),
                        "the corresponding native before and after labels are visible only where a raw fragment is shown");
                    // Re-run the same pre-apply owner predicate on both a
                    // byte-identical completion, a different truncated body,
                    // and an ordinary complete body for that same ID and filename.
                    var differentBody = recordedLines is not null ? CodexAdd("replacement" + suffix) :
                        MuseEdit(before is null ? null : before + suffix, "replacement" + suffix);
                    Require(differentBody.NativeFileChange is not null &&
                        differentBody.NativeFileChange != evt.NativeFileChange,
                        "the provider replay includes an actually different raw record, not merely a duplicate fixture");
                    var completeBody = recordedLines is not null ? CodexAdd("ordinary later text") :
                        MuseEdit("ordinary before text", "ordinary later text");
                    Require(completeBody.NativeFileChange?.NewText == "ordinary later text" &&
                        completeBody.NativeFileChange != evt.NativeFileChange,
                        "the normal provider adapter also supplies a complete recorded edit for the same file and ID");
                    Require(DisplayedFilename(), "the filename visibly belongs to the recorded row before any replay");
                    foreach (var replay in new[] { evt, differentBody, completeBody })
                    {
                        Require(replay.ActivityId == evt.ActivityId && replay.ChangedFiles is [file] &&
                            replay.NativeFileChange?.File == file && replay.Detail is null,
                            "real replayed provider data retains the same correlation and the same displayed file");
                        var canReplay = canBind?.Invoke(projection, [rows, replay.ActivityId, file]) is true;
                        Require(!canReplay, "the pre-apply owner check refuses a second completion of the existing ID");
                        var metadataChanged = projection.Apply(rows, new("owned-" + id, ActivityKind.FileEdit,
                            file, replay.Text, Time, CommandOutput: replay.Detail, ChangedFiles: replay.ChangedFiles),
                            replay.ActivityId, replay.ToolName, completed: true);
                        Require(!metadataChanged, "the exact row metadata did not change on same-file replay");
                        Observe(replay, allow: canReplay);
                        Pump(100);
                        Require(Text(Visible("recordedEditTruncatedNotice")) == noticeText &&
                            Text(Visible("recordedEditTruncatedPatch")) == patch &&
                            Text(Visible("recordedEditTruncatedBefore")) == beforeText &&
                            Text(Visible("recordedEditTruncatedAfter")) == afterText &&
                            row.Item.ChangedFiles is [file] && DisplayedFilename() &&
                            Visible("recordedEditPatch") is null && row.RecordedEditPatch is null &&
                            !row.HasDiff && !row.CanReviewRecordedEdit && row.File is null,
                            "a terminal replay cannot erase, replace or relabel the first read-only truncated record");
                    }
                    Require(Visible("recordedEditPatch") is null && !row.HasDiff && !row.CanReviewRecordedEdit &&
                        row.File is null && vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0 &&
                        engine.GetThread(thread.ThreadId)!.Turns.Single() is { ReferencedFiles.Count: 0 } saved &&
                        saved.Activities.Single() is { CommandOutput: null, Detail: file } &&
                        engine.GetThread(peer.ThreadId)!.Turns.Count == 0 && vm.ComposerText.Length == 0 &&
                        File.ReadAllText(source) == sentinel,
                        "truncated data cannot review/stage, become a file reference or stored output, edit bytes, or reach another conversation");
                }
                finally { window.Close(); }

                bool DisplayedFilename() => timeline.GetVisualDescendants().OfType<FindTextBlock>()
                    .Any(element => element.IsEffectivelyVisible && element.Text == file);

                Control? Visible(string @class) => timeline.GetVisualDescendants().OfType<Control>().SingleOrDefault(
                    element => element.IsEffectivelyVisible && element.Classes.Contains(@class));
            }
        }
        finally { fixture.Delete(recursive: true); }

        static string? Text(Control? element) => element switch
        {
            SelectableTextBlock selectable => selectable.Text,
            TextBlock text => text.Text,
            _ => null,
        };

        static ProviderStreamEvent CodexAdd(string recorded)
        {
            using var body = JsonDocument.Parse($$"""
                {"threadId":"local","turnId":"one","item":{"id":"native-add","type":"fileChange","status":"completed",
                "changes":[{"path":"a.ts","kind":{"type":"add"},"diff":"{{JsonEncodedText.Encode(recorded)}}"}] } }
                """);
            return (ProviderStreamEvent)typeof(CodexCliDriver).GetMethod("ProjectNotification",
                BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, ["item/completed", body.RootElement, new HashSet<string>()])!;
        }

        static ProviderStreamEvent MuseEdit(string? before, string after)
        {
            var args = new Dictionary<string, string> { ["file_path"] = "a.ts", ["new_string"] = after };
            if (before is not null) args.Add("old_string", before);
            // Use the serializer's escaping twice: Muse's args are a JSON string containing an object.
            var json = JsonSerializer.Serialize(new { kind = "toolCall", tool = "edit", status = "completed",
                args = JsonSerializer.Serialize(args) });
            using var document = JsonDocument.Parse(json);
            return (ProviderStreamEvent)typeof(ProviderSetup).GetMethod("PresentMuseItem",
                BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [document.RootElement, "native-muse-edit"])!;
        }
    }
}
