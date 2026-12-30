using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ChatView.browser.test.tsx:460. Native in-memory presentation
    // only: no browser heap, provider, event transport or GC policy changes.
    internal static void NativeThreadImmutableRevisionsFrozen460()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var seed = new InMemoryOrchestrationEngine();
        var ownerId = seed.CreateThread("memory-fixture", "Fixture", "Updated conversation", Selection).ThreadId;
        var peerId = seed.CreateThread("memory-fixture", "Fixture", "Other conversation", Selection).ThreadId;
        foreach (var index in Enumerable.Range(0, 3))
        {
            seed.AppendTurn(ownerId, $"Updated prompt {index}.", $"Answer {index} for updated.", Selection);
            seed.AppendTurn(peerId, $"Other prompt {index}.", $"Answer {index} for other.", Selection);
        }
        var owner = seed.GetThread(ownerId)!;
        var peer = seed.GetThread(peerId)!;
        var engine = new InMemoryOrchestrationEngine([owner, peer]);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { IsSidebarOpen = true };
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var timeline = new MessagesTimeline { DataContext = vm };
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("340,*") };
        Grid.SetColumn(timeline, 1);
        layout.Children.Add(sidebar);
        layout.Children.Add(timeline);
        var window = new Window { Width = 1400, Height = 1000, Content = layout, DataContext = vm };
        var update = typeof(MainWindowViewModel).GetMethod("UpdateThread", hidden,
            binder: null, types: [typeof(ThreadRecord), typeof(bool)], modifiers: null)!;
        var replaced = new List<MemoryRevisionWitness>();
        var physicalSelections = 0;
        window.Show(); window.Activate();
        try
        {
            Select(peerId);
            WaitFor(() => MountedRevision(timeline, vm, peerId, peer.Turns[^1].TurnId, "Answer 2 for other."),
                "actual peer three-turn timeline is initially visible");
            ChatTurnViewModel? stable = null;
            for (var round = 0; round < 6; round++)
            {
                Select(ownerId);
                var before = round == 0 ? "Answer 2 for updated." : $"Update {round - 1}.";
                WaitFor(() => MountedRevision(timeline, vm, ownerId, owner.Turns[^1].TurnId, before),
                    "physical revisit displays the exact preceding immutable answer");
                stable ??= vm.ActiveTurns[^1];
                Require(ReferenceEquals(vm.ActiveTurns[^1], stable), "same native turn owner reused on each physical revisit");
                replaced.Add(UpdateAndObserveRevision(vm, timeline, update, owner, stable, round));
                Select(peerId);
                WaitFor(() => MountedRevision(timeline, vm, peerId, peer.Turns[^1].TurnId, "Answer 2 for other."),
                    "real physical peer visit replaces the actual mounted owner");
                Require(vm.ActiveTurns.Select(turn => turn.Record).SequenceEqual(peer.Turns),
                    "all three unrelated peer turns remain exact");
            }
            Require(replaced.Count == 6 && ImmutableSeed(), "six real native revisions, no original engine record or event mutation");
            Console.WriteLine("Native immutable revision preflight: six actual same-turn answer updates and physical peer revisits, immutable originals intact.");

            // Match the frozen retention window: require the first four of
            // six obsolete immutable graphs to be collectible; do not demand
            // collection of the latest or penultimate snapshot. All retained
            // objects from the update helper are weak references only.
            var collected = false;
            for (var attempt = 0; attempt < 30; attempt++)
            {
                Pump(30);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                if (FirstFourReleased(replaced)) { collected = true; break; }
            }
            Console.WriteLine($"Native immutable revision retention: firstFourReleased={collected}; live masks={string.Join(",", replaced.Select(RevisionLiveMask))}.");
            Require(collected, "first four replaced native thread snapshots, turn arrays and amended turn records must all be released");
            Require(RevisionLiveMask(replaced[^1]) == 7, "the latest observed native graph is still owned while the peer is mounted");
            Select(ownerId);
            WaitFor(() => MountedRevision(timeline, vm, ownerId, owner.Turns[^1].TurnId, "Update 5."),
                "real return still displays the newest exact answer after collection");
            Require(ReferenceEquals(vm.ActiveTurns[^1], stable) && ImmutableSeed(),
                "collection did not dispose the current owner or mutate synthetic engine state");
            Require(physicalSelections == 14, "all fourteen real sidebar selections used an exact arranged native pointer target");
            Console.WriteLine("Native immutable revision physical route: fourteen exact arranged sidebar center hits committed the owned conversations.");
            GC.KeepAlive(vm);
            GC.KeepAlive(window);
            Console.WriteLine("Native immutable revision accepted: actual retained current snapshot, first four obsolete graphs released, exact peer and latest return preserved.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        bool ImmutableSeed() => ReferenceEquals(engine.GetThread(ownerId), owner) &&
            ReferenceEquals(engine.GetThread(peerId), peer) && engine.ListThreads().Count == 2 &&
            engine.GetEvents(ownerId).Count == 0 && engine.GetEvents(peerId).Count == 0 &&
            owner.Turns.Select(turn => turn.AssistantMarkdown).SequenceEqual(
                Enumerable.Range(0, 3).Select(index => $"Answer {index} for updated.")) &&
            peer.Turns.Select(turn => turn.AssistantMarkdown).SequenceEqual(
                Enumerable.Range(0, 3).Select(index => $"Answer {index} for other."));

        void Select(string id)
        {
            Button? Row() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow data && data.Thread.ThreadId == id);
            WaitFor(() => Row() is not null, "the exact native conversation row is mounted");
            var initial = Row()!;
            Console.WriteLine("Native immutable revision pointer initial: " + Geometry(initial));
            Button? target = null;
            Point? point = null;
            try
            {
                // Existence can precede the initial layout/render pass. Wait for
                // the same exact row's ordinary center hit; never redirect a
                // click into a sibling overlay or substitute VM navigation.
                WaitFor(() =>
                {
                    target = Row();
                    point = target is null ? null : Hit(target);
                    return point is not null;
                }, "the native sidebar row owns the actual pointer after bounded arrangement");
            }
            catch
            {
                Console.WriteLine("Native immutable revision pointer blocked: " +
                    (Row() is { } pending ? Geometry(pending) : "row absent"));
                throw;
            }
            var owned = target!;
            var position = point!.Value;
            Require(ReferenceEquals(Row(), owned) && Hit(owned) == position,
                "the native sidebar row owns the actual pointer");
            Console.WriteLine("Native immutable revision pointer ready: " + Geometry(owned));
            window.MouseMove(position);
            window.MouseDown(position, MouseButton.Left);
            window.MouseUp(position, MouseButton.Left);
            Pump(110);
            WaitFor(() => vm.ActiveThread?.ThreadId == id && vm.ActiveTurns.Count == 3,
                "physical sidebar click commits the exact three-turn route");
            physicalSelections++;

            Point? Hit(Button button)
            {
                if (!window.IsActive || !button.IsAttachedToVisualTree() || !button.IsEffectivelyVisible ||
                    !button.IsEffectivelyEnabled || !button.IsArrangeValid ||
                    button.Bounds.Width <= 0 || button.Bounds.Height <= 0 ||
                    !ReferenceEquals(TopLevel.GetTopLevel(button), window)) return null;
                var center = Center(button, window);
                return window.InputHitTest(center) is Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)) ? center : null;
            }

            string Geometry(Button button)
            {
                var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
                var visual = center is { } p ? window.InputHitTest(p) as Visual : null;
                return $"active={window.IsActive}; attached={button.IsAttachedToVisualTree()}; arranged={button.IsArrangeValid}; " +
                    $"enabled={button.IsEffectivelyEnabled}; bounds={button.Bounds}; center={center}; " +
                    $"sameHost={ReferenceEquals(TopLevel.GetTopLevel(button), window)}; hit={visual?.GetType().Name ?? "none"}; " +
                    $"owned={visual is not null && (ReferenceEquals(visual, button) || button.IsVisualAncestorOf(visual))}";
            }
        }
    }

    private sealed record MemoryRevisionWitness(WeakReference<ThreadRecord> Thread,
        WeakReference<IReadOnlyList<ChatTurnRecord>> Turns, WeakReference<ChatTurnRecord> Amended);

    // Keep every strong revision reference, including reflection argument
    // arrays and WaitFor closure, inside one non-inlined stack frame.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MemoryRevisionWitness UpdateAndObserveRevision(MainWindowViewModel vm, MessagesTimeline timeline,
        MethodInfo update, ThreadRecord seed, ChatTurnViewModel stable, int round)
    {
        var before = vm.ActiveThread!;
        var answer = $"Update {round}.";
        var turns = before.Turns.ToArray();
        turns[^1] = turns[^1] with { AssistantMarkdown = answer, WorkLog = null };
        update.Invoke(vm, [before with { Turns = turns }, false]);
        WaitFor(() => MountedRevision(timeline, vm, seed.ThreadId, seed.Turns[^1].TurnId, answer),
            "production same-thread revision reaches actual mounted settled text");
        var current = vm.ActiveThread!;
        Require(!ReferenceEquals(current, before) && !ReferenceEquals(current.Turns, before.Turns) &&
            !ReferenceEquals(current.Turns[^1], before.Turns[^1]) &&
            ReferenceEquals(current, vm.Threads.Single(thread => thread.ThreadId == seed.ThreadId)) &&
            ReferenceEquals(current.Turns[^1], stable.Record) && ReferenceEquals(vm.ActiveTurns[^1], stable) &&
            current.Turns.Take(2).Zip(seed.Turns.Take(2)).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
            current.Turns.Select(turn => turn.TurnId).SequenceEqual(seed.Turns.Select(turn => turn.TurnId)),
            "capture actual new mounted graph, exact same logical turn and unchanged two earlier records");
        return new(new(current), new(current.Turns), new(current.Turns[^1]));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool MountedRevision(MessagesTimeline timeline, MainWindowViewModel vm, string threadId,
        string turnId, string expected)
    {
        if (vm.ActiveThread?.ThreadId != threadId || vm.ActiveTurns.Count != 3 ||
            vm.ActiveTurns[^1].Record.TurnId != turnId || vm.ActiveTurns[^1].Record.AssistantMarkdown != expected)
            return false;
        var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
        return timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
            body.Name == "SettledAssistantMessage" && body.IsEffectivelyVisible &&
            ReferenceEquals(body.Turn, vm.ActiveTurns[^1]) && body.SourceText == expected &&
            body.GetVisualDescendants().OfType<FindTextBlock>().Any(block =>
                block.IsEffectivelyVisible && block.IsArrangeValid && block.Bounds.Height > 0 &&
                block.TranslatePoint(default, scroll) is { } at &&
                at.Y >= 0 && at.Y + block.Bounds.Height <= scroll.Viewport.Height &&
                (block.Inlines is { Count: > 0 } inlines
                    ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text) == expected));
    }

    // A successful TryGetTarget must not root a snapshot across the next GC.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RevisionLiveMask(MemoryRevisionWitness witness) =>
        (witness.Thread.TryGetTarget(out _) ? 1 : 0) |
        (witness.Turns.TryGetTarget(out _) ? 2 : 0) |
        (witness.Amended.TryGetTarget(out _) ? 4 : 0);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool FirstFourReleased(List<MemoryRevisionWitness> witnesses) =>
        witnesses.Take(4).All(witness => RevisionLiveMask(witness) == 0);
}
