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
        var vm = new MainWindowViewModel(engine) { ActiveThread = thread with { Status = ThreadStatus.Running } };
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
        Require(vm.CanSteer, "a running Codex turn with a ready native lease advertises steer");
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

    private static void SessionFollowUpBadgeAndReceipt()
    {
        var at = DateTimeOffset.Now.ToString("O");
        var model = new ChatTurnViewModel(new("follow-up-timeline", "Original", "", "Antigravity", "Fixture",
            "", at, [], [], Execution: new(Selection, null, null))) { IsLive = true };
        object? Live(string method, params object[] args) =>
            typeof(ChatTurnViewModel).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, args);
        Live("ApplyKeyedReply", "original", "Original reply ends here", false);
        Live("ShowPendingNativeFollowUp", "Check the other file");
        var pending = model.CollapsedSteers.Single();
        Require(pending.Pending && model.NativeSteerInputs.Count == 0 && model.Record.Execution?.NativeSteerMessages is null,
            "the pending follow-up is shown but not persisted or treated as accepted");
        Live("ClearPendingNativeFollowUp");
        Require(model.CollapsedSteers.Count == 0, "an unsuccessful follow-up leaves no timeline marker");
        Live("ShowPendingNativeFollowUp", "Check the other file");
        var boundary = (TurnSteerMessage)Live("CaptureNativeFollowUpBoundary")!;
        Live("ApplyKeyedReply", "following", "Reply after follow-up", false);
        Live("RecordNativeFollowUp", "Check the other file", true, boundary);
        var marker = model.Record.Execution!.NativeSteerMessages!.Single();
        var rows = model.PresentedWorkRows.ToArray();
        Require(marker is { SessionOnly: true, AfterProgressCount: 1 } &&
            rows[0] is TurnProgressViewModel previous && previous.Markdown == "Original reply ends here" &&
            rows[1] is TurnSteerMessage confirmed && confirmed == marker,
            "session follow-up retains the prior reply's observed boundary even after later assistant output arrives");
        var row = new SteeredMessageRow { DataContext = pending };
        var window = new Window { Width = 500, Height = 200, Content = row };
        window.Show();
        try
        {
            Pump(60);
            Require(row.FindControl<StackPanel>("PendingSteerBadge")!.IsEffectivelyVisible &&
                !row.FindControl<StackPanel>("SessionFollowUpBadge")!.IsEffectivelyVisible,
                "pending guide shows waiting to be read and no confirmed label");
            row.DataContext = marker;
            Pump(60);
            Require(!row.FindControl<StackPanel>("PendingSteerBadge")!.IsEffectivelyVisible &&
                !row.FindControl<StackPanel>("SteerBadge")!.IsEffectivelyVisible &&
                row.FindControl<StackPanel>("SessionFollowUpBadge")!.IsEffectivelyVisible,
                "correlated session delivery has its own badge, never the native turn steer badge");
        }
        finally { window.Close(); }
    }

    private static void UnconfirmedSteerKeepsDraft(ProviderDriverKind driver)
    {
        var engine = new InMemoryOrchestrationEngine();
        var selection = new ModelSelection("native-fixture", driver, "offline", "");
        var thread = engine.CreateThread("fixture", "Fixture", "Unavailable native steer", selection);
        var vm = new MainWindowViewModel(engine) { ActiveThread = null };
        var type = typeof(MainWindowViewModel);
        typeof(SettingsViewModel).GetMethod("BindComposerPreferences", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(vm.Settings, [new ComposerPreferences(FollowUp: ComposerFollowUp.Steer), (Action<ComposerPreferences>)(_ => { })]);
        var model = new ModelDescriptor(selection.ModelId, "Offline fixture", driver, [], "");
        var provider = new ProviderInstanceInfo(selection.InstanceId, driver, "Offline provider", "", true, true, [model]);
        type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
        using var run = new CancellationTokenSource();
        ((IDictionary)type.GetField("_liveRuns", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!)
            .Add(thread.ThreadId, run);
        vm.ActiveThread = thread with { Status = ThreadStatus.Running };
        Require(vm.SelectedProvider?.Driver == driver, "selected the offline fixture's provider without credentials");
        const string draft = "Please guide the running session";
        vm.ComposerText = draft;

        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 910, Height = 480, Content = composer };
        window.Show();
        try
        {
            Pump(120);
            var send = composer.FindControl<Button>("FollowUpSendButton")!;
            Require(send.IsEffectivelyVisible && send.IsEffectivelyEnabled && vm.CanSendActiveFollowUp && !vm.CanSteer,
                "this in-flight provider supports a follow-up action but cannot confirm native steering");
            var menu = send.ContextMenu!;
            menu.Open(send);
            Pump(100);
            var menuItems = menu.Items.OfType<MenuItem>().ToArray();
            Require(menuItems.Length == 2 && !menuItems[0].IsEffectivelyEnabled && menuItems[1].IsEffectivelyEnabled,
                "actual send menu disables unconfirmed steering and leaves explicit Queue available");
            menu.Close();
            Pump(80);
            Click(window, send);
            Require(vm.ComposerText == draft && vm.HasAttachmentFeedback && vm.QueuedPrompts.Count == 0,
                "the real default send button does not downgrade an unavailable steer to Queue");
            Send("steer");
            Require(vm.ComposerText == draft && vm.HasAttachmentFeedback && vm.QueuedPrompts.Count == 0 &&
                engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "unavailable steer follows the actual command path, retains draft and never creates a queue entry or a turn");
            Send("queue");
            Require(vm.ComposerText.Length == 0 && vm.QueuedPrompts.Count == 1 &&
                vm.QueuedPrompts[0].Submission.Text == draft && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "only the user-selected Queue action enqueues the draft");
        }
        finally { window.Close(); }

        void Send(string action)
        {
            var task = vm.SendPromptCommand.ExecuteAsync(action);
            for (var i = 0; i < 30 && !task.IsCompleted; i++) Pump(20);
            Require(task.IsCompleted, "offline composer action settled");
            task.GetAwaiter().GetResult();
        }
    }

    internal static void NativeSteerTimeline()
    {
        NativeSteerComposerFeedback();
        SessionFollowUpBadgeAndReceipt();
        UnconfirmedSteerKeepsDraft(ProviderDriverKind.Claude);
        UnconfirmedSteerKeepsDraft(ProviderDriverKind.Antigravity);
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
