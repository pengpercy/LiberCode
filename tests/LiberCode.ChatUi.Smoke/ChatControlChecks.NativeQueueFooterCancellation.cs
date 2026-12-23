using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Cancellation detaches the old lease before its callbacks unwind.
    // No queue send command is invoked in this mounted notification regression.
    internal static void NativeQueueFooterCancellation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "queue-footer-cancellation-fixture";
        const string draft = "Unsent independent draft";
        using var fixture = new TempInspectorFindDirectory();
        var path = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(path);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, fixture.Root.FullName);
        var owner = store.CreateThread(project, "Fixture", "Queue cancellation owner", Selection);
        var queued = new StoredComposerPrompt(Guid.NewGuid(), owner.ThreadId, "Exact unchanged queue row", Selection, null, null, 1);
        Require(store.TryQueueComposerPrompt(queued, false), "one durable unclaimed queue row");
        store.WriteComposerDraft(owner.ThreadId, draft);
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == owner.ThreadId);
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 950, Height = 725, Content = composer, DataContext = vm };
        window.Show();
        var begin = typeof(MainWindowViewModel).GetMethod("TryBeginComposerQueueOperation", hidden)!;
        var cancel = typeof(MainWindowViewModel).GetMethod("CancelComposerDraftOperations", hidden)!;
        var busy = typeof(MainWindowViewModel).GetProperty("IsSavingCurrentComposerQueue", hidden)!;
        IDisposable? retired = null, current = null;
        try
        {
            Button? Footer() => composer.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.RunQueuedPromptCommand));
            bool Available(bool value) => Footer() is { } button && button.IsEffectivelyEnabled == value &&
                vm.RunQueuedPromptCommand.CanExecute(null) == value && (bool)busy.GetValue(vm)! != value;
            WaitFor(() => Available(true) && vm.QueuedPrompts.SingleOrDefault()?.Id == queued.Id &&
                vm.ComposerText == draft && !vm.IsActiveThreadRunning, "idle exact owner footer is available");
            retired = (IDisposable?)begin.Invoke(vm, null);
            Require(retired is not null, "actual exclusive owner lease acquired");
            WaitFor(() => Available(false), "actual exclusive owner lease disables footer");
            cancel.Invoke(vm, [owner.ThreadId]);
            WaitFor(() => Available(true), "detached cancellation re-enables footer before retired lease disposal");
            current = (IDisposable?)begin.Invoke(vm, null);
            Require(current is not null, "same owner obtains new exclusive lease");
            WaitFor(() => Available(false), "new exclusive lease disables footer");
            retired.Dispose();
            retired = null;
            Pump(100);
            Require(Available(false), "retired exclusive disposal cannot enable the newer exact owner lease");
            current.Dispose();
            current = null;
            WaitFor(() => Available(true), "only current exact lease release restores footer");
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Require(observer.ReadComposerQueue() is [var same] && same.Id == queued.Id && !same.Claimed &&
                same.Text == queued.Text && observer.ReadComposerDraft(owner.ThreadId) == draft &&
                vm.ComposerText == draft && observer.GetThread(owner.ThreadId)!.Turns.Count == 0,
                "cancellation and lease replacement never alter queue, draft or turn state");
            Console.WriteLine("native queue footer cancellation accepted: detached lease release and retired disposal preserve newer owner busy state, no sends");
        }
        finally
        {
            retired?.Dispose();
            current?.Dispose();
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
