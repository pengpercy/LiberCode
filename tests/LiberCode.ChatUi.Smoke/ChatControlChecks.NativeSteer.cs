using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void NativeSteerComposerFeedback()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture", "Fixture", "Native steer composer", Selection);
        var vm = new MainWindowViewModel(engine) { ActiveThread = thread };
        var model = new ChatTurnViewModel(new("steer-feedback", "Original", "", "Codex", "Fixture",
            "", DateTimeOffset.UtcNow.ToString("O"), [], [], Execution: new(Selection, null, null))) { IsLive = true };
        using var run = new CancellationTokenSource();
        var identity = new NativeSteerTurnIdentity(Guid.NewGuid(), "fixture-thread", "fixture-turn");
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(MainWindowViewModel);
        IDictionary Field(string name) => (IDictionary)type.GetField(name, flags)!.GetValue(vm)!;
        var ownerType = type.GetNestedType("NativeFollowUpOwner", BindingFlags.NonPublic)!;
        var scopeType = type.GetNestedType("ProviderExecutionScope", BindingFlags.NonPublic)!;
        var owner = Activator.CreateInstance(ownerType, run, identity.RunId, model)!;
        Field("_liveRuns").Add(thread.ThreadId, run);
        Field("_nativeFollowUps").Add(thread.ThreadId, owner);
        Field("_activeProviderExecutions").Add(thread.ThreadId,
            Activator.CreateInstance(scopeType, Selection, thread.RuntimeMode, thread.InteractionMode, true, true, null)!);
        var rejected = true;
        var lease = new NativeSteerLease(identity, new(Selection, thread.RuntimeMode, thread.InteractionMode), true,
            (_, _) => ValueTask.FromResult(rejected ? new NativeSteerReceipt(null, true) : new(identity.NativeTurnId)));
        ownerType.GetMethod("Register", flags)!.Invoke(owner, [new ProviderNativeSteerRegistration(identity, lease)]);
        const string draft = "Please also check this fixture";
        vm.ComposerText = draft;
        var submission = new ComposerSubmission(draft, [], Selection.InstanceId, [],
            RuntimeCeiling: thread.RuntimeMode, InteractionCeiling: thread.InteractionMode);
        var dispatch = type.GetMethod("TryDispatchSteerAsync", flags)!;
        bool Send() => ((Task<bool>)dispatch.Invoke(vm, [submission, Selection, (Func<bool>)(() => true)])!).GetAwaiter().GetResult();
        Require(Send() && vm.HasAttachmentFeedback && vm.ComposerText == draft && model.NativeSteerInputs.Count == 0,
            "a rejection still keeps its composer feedback and the draft");
        rejected = false;
        Require(Send() && !vm.HasAttachmentFeedback && vm.ComposerText.Length == 0 &&
            model.NativeSteerInputs.SequenceEqual([draft]),
            "a confirmed steer clears composer feedback but records one steer in the active timeline");
    }

    internal static void NativeSteerTimeline()
    {
        NativeSteerComposerFeedback();
        var now = DateTimeOffset.Now;
        var at = now.ToString("O");
        var model = new ChatTurnViewModel(new("native-steer-live", "Original question", "", "Codex", "Fixture",
            "", at, [], [], Execution: new(Selection, null, null))) { IsLive = true };
        void Live(string method, params object[] args) =>
            typeof(ChatTurnViewModel).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, args);
        var before = new TurnActivityItem("prior-work", ActivityKind.Command, "Before steer", "", at);
        var after = new TurnActivityItem("later-work", ActivityKind.Command, "After steer", "", at);
        Live("SetLiveActivities", (object)new[] { before });
        Live("ApplyKeyedReply", "prior-text", "Assistant reply before the steer", false);
        Live("RecordNativeSteer", "Please also check the fixture");
        Live("SetLiveActivities", (object)new[] { before, after });
        Live("ApplyKeyedReply", "later-text", "Assistant reply after the steer", false);
        var saved = model.Record.Execution!;
        var rows = model.PresentedWorkRows.ToArray();
        Require(rows.Length == 4 && rows[0] is TurnActivityViewModel a && a.Item.Id == before.Id &&
            rows[1] is TurnProgressViewModel p && p.Markdown == "Assistant reply before the steer" &&
            rows[2] is TurnSteerMessage steer && steer.Text == "Please also check the fixture" &&
            rows[3] is TurnActivityViewModel b && b.Item.Id == after.Id,
            "accepted steer separates real progress from later work during the active turn");
        var trace = (TurnWorkLog)typeof(ChatTurnViewModel).GetMethod("FinishWorkLog", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(model, [now, 1000L])!;
        Require(trace.FinalMarkdown == "Assistant reply after the steer" && trace.ProgressMessages.Count == 1,
            "a user steer is never mistaken for assistant markdown");

        var dir = Directory.CreateTempSubdirectory("libercode-steer-history-");
        Window? window = null;
        try
        {
            var path = Path.Combine(dir.FullName, "chat.db");
            string id;
            using (var store = new SqliteOrchestrationEngine(path))
            {
                id = store.CreateThread("fixture", "Fixture", "Native steer", Selection).ThreadId;
                store.AppendTurn(id, "Original question", trace.FinalMarkdown, Selection,
                    activities: [before, after], execution: saved, workLog: trace);
            }

            using var reopened = new SqliteOrchestrationEngine(path);
            var thread = reopened.GetThread(id)!;
            Require(thread.Turns.Single().Execution?.NativeSteerMessages?.Count == 1, "reopened history retains steer provenance");
            var vm = new MainWindowViewModel(reopened, staticPreview: true) { ActiveThread = thread };
            var timeline = new MessagesTimeline { DataContext = vm };
            window = new Window { Width = 1080, Height = 790, Content = timeline };
            window.Show();
            Pump(300);

            var compact = VisibleRow();
            var badge = compact.FindControl<StackPanel>("SteerBadge")!;
            var message = compact.FindControl<FindTextBlock>("SearchNativeSteer")!;
            Require(badge.IsEffectivelyVisible && badge.HorizontalAlignment == HorizontalAlignment.Right &&
                badge.GetVisualDescendants().OfType<SymbolIcon>().Single().IconKey == "SteerIcon" &&
                badge.GetVisualDescendants().OfType<TextBlock>().Single().Text is "引导" or "Steer" &&
                badge.TranslatePoint(default, timeline)!.Value.Y < message.TranslatePoint(default, timeline)!.Value.Y,
                "subtle right-aligned steer glyph and label appear above, not inside, the bubble");
            var work = timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Name == "TurnWorkHeader" && button.IsEffectivelyVisible);
            Click(window, work, 330);
            var expanded = VisibleRow();
            var progress = timeline.GetVisualDescendants().OfType<MarkdownBody>().Single(control =>
                control.IsEffectivelyVisible && control.SourceText == "Assistant reply before the steer");
            Require(expanded.TranslatePoint(default, timeline)!.Value.Y > progress.TranslatePoint(default, timeline)!.Value.Y,
                "expanded work restores the steer to its position after the earlier progress");
            Click(window, work, 330);
            Require(VisibleRow().IsEffectivelyVisible, "collapsing work does not hide or duplicate the steer");
            SteeredMessageRow VisibleRow() => timeline.GetVisualDescendants().OfType<SteeredMessageRow>()
                .Single(row => row.IsEffectivelyVisible);
        }
        finally
        {
            window?.Close();
            dir.Delete(true);
        }
        Console.WriteLine("Native steer: active row order, SQLite reopen, right-aligned badge, expanded/collapsed visibility");
    }
}
