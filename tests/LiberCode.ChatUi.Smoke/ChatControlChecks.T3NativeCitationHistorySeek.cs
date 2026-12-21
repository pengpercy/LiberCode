using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Views;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeCitationHistorySeek()
    {
        const string quote = "First synthetic response";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("citation-history-fixture", "Fixture", "Citation history", Selection);
        var source = engine.AppendTurn(thread.ThreadId, "First synthetic prompt", quote, Selection);
        for (var i = 0; i < 24; i++)
            engine.AppendTurn(thread.ThreadId, $"Synthetic prompt {i}", $"Synthetic reply {i}", Selection);
        var view = CreateT3UiWorkspace(engine, engine.GetThread(thread.ThreadId)!);
        bool SourceProjected() => view.ActiveTurns.Any(turn => turn.Record.TurnId == source.TurnId && turn.HasFinalReply);
        var jumps = new List<(string Id, bool Projected)>();
        var jumpEvent = typeof(MainWindowViewModel).GetEvent("AssistantMessageRequested", BindingFlags.Instance | BindingFlags.NonPublic)!;
        jumpEvent.GetAddMethod(nonPublic: true)!.Invoke(view,
            new object[] { (Action<string>)(id => jumps.Add((id, SourceProjected()))) });

        Require(!SourceProjected() && view.ActiveTurns.FirstOrDefault()?.ShowEarlierHistory == true, "citation starts outside the native loaded window");
        view.OpenReplySourceCommand.Execute(new TurnReplyReference(thread.ThreadId, source.TurnId, quote));
        Require(jumps.SequenceEqual([(source.TurnId, true)]) && view.ActiveThread?.ThreadId == thread.ThreadId,
            "one local citation selection projects its earlier response before publishing the exact jump");

        var projected = view.ActiveTurns.ToArray();
        view.OpenReplySourceCommand.Execute(new TurnReplyReference(thread.ThreadId, "absent-citation", quote));
        Require(jumps.Count == 1 && view.AttachmentFeedback.Length > 0 && view.ActiveTurns.SequenceEqual(projected),
            "missing synthetic source reports unavailability without paging or jumping again");
        NativeTwoCitationHistoryGaps();
    }

    private static void NativeTwoCitationHistoryGaps()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const int early = 15, middle = 55, count = 120;
        var root = Directory.CreateTempSubdirectory("libercode-two-real-citation-gaps-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var database = Path.Combine(root.FullName, "history.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:two-citation-gaps", root.CreateSubdirectory("checkout").FullName);
            var thread = store.CreateThread("two-citation-gaps", "Fixture", "Two real history citations", Selection);
            var turns = new List<ChatTurnRecord>(count);
            for (var i = 0; i < count; i++)
            {
                var cited = i == middle ? early : i == count - 1 ? middle : -1;
                var reply = cited < 0 ? null : new TurnReplyReference(thread.ThreadId, turns[cited].TurnId, Answer(cited));
                turns.Add(store.AppendTurn(thread.ThreadId, $"Stored prompt {i:D3}", Answer(i), Selection, replyTo: reply));
            }
            store.WriteComposerDraft(thread.ThreadId, "Keep this unsent draft");
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var timeline = new MessagesTimeline { DataContext = vm };
            window = new Window { Width = 780, Height = 560, Content = timeline };
            window.Show();
            window.Activate();
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var list = timeline.FindControl<ItemsControl>("TurnList")!;
            WaitFor(() => vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ActiveTurns.Count == TimelineHistoryPaging.InitialUserTurns &&
                Current().SequenceEqual(Enumerable.Range(count - TimelineHistoryPaging.InitialUserTurns, TimelineHistoryPaging.InitialUserTurns)) &&
                ReplyButton(count - 1, middle) is { } tailReply && OwnedHit(tailReply) is not null,
                "the actual initial viewport contains only the genuine latest page and its exact owned tail ReplyTo");
            var tailModel = vm.ActiveTurns.Single(item => item.Record.TurnId == turns[^1].TurnId);
            ClickExact(ReplyButton(count - 1, middle)!);
            WaitFor(() => ResponseVisible(middle),
                "the first physical reply jumps to the exact settled middle assistant response in the real viewport");
            var middleModel = vm.ActiveTurns.Single(item => item.Record.TurnId == turns[middle].TurnId);
            var middleReply = ReplyButton(middle, early);
            Require(middleReply is not null, "the exact middle saved user bubble has its authored earlier ReplyTo in the native row");
            middleReply!.BringIntoView();
            ClickExact(middleReply);
            WaitFor(() => ResponseVisible(early),
                "the second physical reply jumps to the exact settled earlier assistant response in the real viewport");

            var loaded = Current();
            var boundaries = RightGapBoundaries(loaded);
            Require(boundaries.Length == 2 && loaded.Contains(early) && loaded.Contains(middle) && loaded.Contains(count - 1) &&
                loaded.SequenceEqual(loaded.Distinct().Order()) &&
                vm.ActiveTurns.Any(item => ReferenceEquals(item, middleModel)) && vm.ActiveTurns.Any(item => ReferenceEquals(item, tailModel)),
                "native timeline two citation gaps red: both correct physical jumps retain three genuine ordered disjoint history windows");

            var firstRight = boundaries[0];
            var secondRight = boundaries[1];
            Require(!loaded.Contains(firstRight - 1) && !loaded.Contains(secondRight - 1),
                "both actual boundaries have a missing durable neighbor, not an invented placeholder turn");
            FillGap(firstRight, stillMissing: secondRight - 1);
            Require(RightGapBoundaries(Current()).Contains(secondRight),
                "filling the first interior gap leaves the independent second gap represented in history");
            FillGap(secondRight, stillMissing: null);
            Require(vm.ActiveTurns.Any(item => ReferenceEquals(item, middleModel)) &&
                vm.ActiveTurns.Any(item => ReferenceEquals(item, tailModel)) &&
                Current().SequenceEqual(Current().Distinct().Order()),
                "both genuine window identities and durable order remain after opening separate gaps");
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(observer.GetThread(thread.ThreadId)!.Turns.Select(turn => (turn.TurnId, turn.UserMessage, turn.AssistantMarkdown, turn.ReplyTo))
                    .SequenceEqual(turns.Select(turn => (turn.TurnId, turn.UserMessage, turn.AssistantMarkdown, turn.ReplyTo))) &&
                observer.ReadComposerDraft(thread.ThreadId) == "Keep this unsent draft" && observer.ReadComposerQueue().Count == 0,
                "reply navigation and loading already-authorized local history do not change turns, citations, the draft, or the queue");

            int[] Current() => vm.ActiveTurns.Select(model => turns.FindIndex(turn => turn.TurnId == model.Record.TurnId)).ToArray();

            static int[] RightGapBoundaries(int[] ordered) => ordered.Zip(ordered.Skip(1))
                .Where(pair => pair.First >= 0 && pair.Second > pair.First + 1).Select(pair => pair.Second).ToArray();

            Button? ReplyButton(int from, int to) => timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.DataContext is ChatTurnViewModel owner && owner.Record.TurnId == turns[from].TurnId &&
                button.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible && label.Text == Answer(to)));

            bool ResponseVisible(int index)
            {
                var viewport = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault(content =>
                    ReferenceEquals(content.FindAncestorOfType<ScrollViewer>(), scroll));
                if (viewport is null || viewport.Bounds.Height <= 0) return false;
                return timeline.GetVisualDescendants().OfType<Control>().Any(response =>
                    response.Name == "SearchAssistantMessage" && response.IsEffectivelyVisible &&
                    response.DataContext is ChatTurnViewModel owner && owner.Record.TurnId == turns[index].TurnId &&
                    owner.AssistantMessage == Answer(index) && response is CitationResponseTarget
                    {
                        Child: MarkdownBody { IsEffectivelyVisible: true } body
                    } && body.SourceText == Answer(index) && body.Bounds.Height > 0 &&
                    body.TranslatePoint(default, viewport) is { } origin &&
                    origin.Y >= -3 && origin.Y < viewport.Bounds.Height && response.Bounds.Height > 0);
            }

            Button? GapButtonAt(int right) => timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "LoadSkippedTurns" && button.IsEffectivelyVisible &&
                button.DataContext is ChatTurnViewModel owner && owner.Record.TurnId == turns[right].TurnId);

            void FillGap(int right, int? stillMissing)
            {
                var projected = vm.ActiveTurns.Single(item => item.Record.TurnId == turns[right].TurnId);
                var index = Array.IndexOf(vm.ActiveTurns.ToArray(), projected);
                list.ScrollIntoView(index);
                Button? gap = null;
                WaitFor(() => (gap = GapButtonAt(right)) is not null,
                    "the exact interior gap control is mounted on its genuine visible right-boundary turn");
                gap!.BringIntoView();
                WaitFor(() => OwnedHit(gap) is not null, "the independently scoped gap button has a genuine physical hit");
                var before = AnchorY();
                Require(before >= 0 && before < scroll.Viewport.Height + 40,
                    "the first right-boundary message next to the real gap is measured at the current viewport");
                ClickExact(gap);
                WaitFor(() => Current().Contains(right - 1) &&
                    vm.ActiveTurns.Any(item => ReferenceEquals(item, projected)) &&
                    Math.Abs(AnchorY() - before) <= 2,
                    "a real gap click loads adjacent durable history and maintains the same right-boundary viewport anchor");
                if (stillMissing is { } absent)
                    Require(!Current().Contains(absent), "opening one gap must not fill the independent other gap");

                double AnchorY() => timeline.GetVisualDescendants().OfType<StackPanel>()
                    .SingleOrDefault(row => row.Name == "TurnContent" && ReferenceEquals(row.DataContext, projected))
                    ?.TranslatePoint(default, scroll)?.Y ?? double.PositiveInfinity;
            }

            Point? OwnedHit(Button button)
            {
                if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
                    button.Bounds is not { Width: > 0, Height: > 0 }) return null;
                foreach (var x in new[] { .5, .25, .75 })
                foreach (var y in new[] { .5, .25, .75 })
                    if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is { } at &&
                        window.InputHitTest(at) is Visual hit && (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)))
                        return at;
                return null;
            }

            void ClickExact(Button button)
            {
                Point? hit = null;
                WaitFor(() => (hit = OwnedHit(button)) is not null, "the genuine current native reply or gap control owns the pointer");
                window.MouseMove(hit!.Value);
                window.MouseDown(hit.Value, MouseButton.Left);
                window.MouseUp(hit.Value, MouseButton.Left);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            root.Delete(recursive: true);
        }

        static string Answer(int index) => $"Unique durable assistant response {index:D3}";
    }
}
