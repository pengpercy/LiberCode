using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native counterpart of threadQueueControlPresentation.test.ts:6:
    // the existing stopped-thread FIFO footer must reflect busy admission.
    // This test never invokes either an enabled or a disabled send command.
    internal static void NativeQueueFooterBusy()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "native-queue-footer-busy-fixture";
        const string mainDraft = "Separate unsent main draft";
        const string peerDraft = "Independent peer draft";
        using var fixture = new TempInspectorFindDirectory();
        var path = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(path);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + projectId, fixture.Root.FullName);
        var owner = store.CreateThread(projectId, "Fixture", "Queue owner", Selection);
        var peer = store.CreateThread(projectId, "Fixture", "Peer", Selection);
        var first = new StoredComposerPrompt(Guid.NewGuid(), owner.ThreadId, "First queued message", Selection, null, null, 1);
        var second = new StoredComposerPrompt(Guid.NewGuid(), owner.ThreadId, "Second queued message", Selection, null, null, 2);
        var other = new StoredComposerPrompt(Guid.NewGuid(), peer.ThreadId, "Peer queued message", Selection, null, null, 1);
        Require(store.TryQueueComposerPrompt(first, promote: false) &&
            store.TryQueueComposerPrompt(second, promote: false) &&
            store.TryQueueComposerPrompt(other, promote: false), "exact persistent FIFO owner and peer fixture");
        store.WriteComposerDraft(owner.ThreadId, mainDraft);
        store.WriteComposerDraft(peer.ThreadId, peerDraft);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "inert queue fixture disables background updates");
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == owner.ThreadId);
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 1100, Height = 950, Content = composer, DataContext = vm };
        window.Show(); window.Activate(); Pump(120);
        var settle = typeof(MainWindowViewModel).GetMethod("SetSettlementLabel", hidden)!;
        var begin = typeof(MainWindowViewModel).GetMethod("TryBeginComposerQueueOperation", hidden)!;
        var busy = typeof(MainWindowViewModel).GetProperty("IsSavingCurrentComposerQueue", hidden)!;
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        IDisposable? operation = null;
        try
        {
            Button? Footer() => composer.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.RunQueuedPromptCommand));
            WaitFor(() => Footer() is { IsEffectivelyEnabled: true, IsArrangeValid: true } &&
                vm.QueuedPrompts.Select(row => row.Id).SequenceEqual([first.Id, second.Id]) &&
                !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling && vm.ComposerText == mainDraft,
                "actual stopped conversation mounts its enabled FIFO footer and independent draft");
            var footer = Footer()!;
            footer.BringIntoView();
            WaitFor(() => footer.Bounds.Width > 0 && footer.Bounds.Height > 0 &&
                footer.TranslatePoint(new Point(footer.Bounds.Width / 2, footer.Bounds.Height / 2), window) is { } point &&
                window.InputHitTest(point) is Visual hit && (ReferenceEquals(footer, hit) || footer.IsVisualAncestorOf(hit)),
                "real footer is physically hit-testable in the mounted Composer");
            Require(!vm.IsActiveThreadRunning && !(bool)busy.GetValue(vm)! &&
                vm.RunQueuedPromptCommand.CanExecute(null) && Immutable(), "idle exact owner can start next FIFO item");
            Console.WriteLine("native queue footer preflight: mounted stopped owner has hit-testable enabled next-message footer, exact FIFO and peer unchanged");

            // A peer's settlement must never disable the current owner's footer.
            settle.Invoke(vm, [peer.ThreadId, "Peer settlement fixture"]);
            Pump(100);
            Require(!vm.IsActiveThreadSettling && Footer() is { IsEffectivelyEnabled: true } && Immutable(),
                "another conversation's settlement is not the active owner's busy state");
            settle.Invoke(vm, new object?[] { peer.ThreadId, null });

            // Use the exact production settlement transition, with no live run,
            // not a fake UI flag. No send is ever invoked during either state.
            settle.Invoke(vm, [owner.ThreadId, "Owned settlement fixture"]);
            Pump(120);
            Require(vm.IsActiveThreadSettling && !vm.IsActiveThreadRunning && Footer() is not null && Immutable(),
                "active exact settlement retains the stopped footer and FIFO");
            var settlingDisabled = !Footer()!.IsEffectivelyEnabled && !vm.RunQueuedPromptCommand.CanExecute(null);
            settle.Invoke(vm, new object?[] { owner.ThreadId, null });
            WaitFor(() => !vm.IsActiveThreadSettling && Footer() is { IsEffectivelyEnabled: true },
                "settlement completion restores the existing actual footer");

            // The real exclusive operation is scoped to the current draft owner;
            // this opens no provider and performs no queue write.
            operation = (IDisposable?)begin.Invoke(vm, null);
            Require(operation is not null && (bool)busy.GetValue(vm)! &&
                !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling, "exact owner holds a real exclusive queue-save operation");
            Pump(120);
            Require(Footer() is not null && Immutable(), "queue-save state retains the stopped footer, ordered snapshots and peer");
            var savingDisabled = !Footer()!.IsEffectivelyEnabled && !vm.RunQueuedPromptCommand.CanExecute(null);
            operation.Dispose();
            operation = null;
            WaitFor(() => !(bool)busy.GetValue(vm)! && Footer() is { IsEffectivelyEnabled: true } &&
                vm.RunQueuedPromptCommand.CanExecute(null), "exclusive queue-save release restores actual footer availability");
            Require(Immutable(), "all busy transitions leave exact FIFO, drafts, peer and zero turns untouched");
            if (!settlingDisabled && !savingDisabled)
                Console.WriteLine("native queue footer old outcome: settlement and exclusive save both leave the visible next-message footer enabled despite native admission guards");
            Require(settlingDisabled && savingDisabled,
                "native queue footer red: the mounted next-message footer must disable for exact active settlement and save, then restore");
            Console.WriteLine("native queue footer accepted: exact active settlement and save disable next-message footer, release restores, FIFO and peer unchanged");

            bool Immutable()
            {
                var rows = observer.ReadComposerQueue();
                var active = rows.Where(row => row.ThreadId == owner.ThreadId).ToArray();
                var independent = rows.Where(row => row.ThreadId == peer.ThreadId).ToArray();
                return active.Select(row => row.Id).SequenceEqual([first.Id, second.Id]) &&
                    active.Select(row => row.Text).SequenceEqual([first.Text, second.Text]) &&
                    active.All(row => !row.Claimed) && independent is [{ Claimed: false }] &&
                    independent[0].Id == other.Id && independent[0].Text == other.Text &&
                    vm.QueuedPrompts.Select(row => row.Id).SequenceEqual([first.Id, second.Id]) &&
                    observer.ReadComposerDraft(owner.ThreadId) == mainDraft && vm.ComposerText == mainDraft &&
                    observer.ReadComposerDraft(peer.ThreadId) == peerDraft &&
                    observer.GetThread(owner.ThreadId)!.Turns.Count == 0 && observer.GetThread(peer.ThreadId)!.Turns.Count == 0;
            }
        }
        finally
        {
            operation?.Dispose();
            settle.Invoke(vm, new object?[] { owner.ThreadId, null });
            settle.Invoke(vm, new object?[] { peer.ThreadId, null });
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
