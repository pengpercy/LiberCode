using Avalonia.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAutoSettleScheduler()
    {
        var project = Guid.NewGuid().ToString("N");
        using var root = new TempInspectorFindDirectory();
        var db = Path.Combine(root.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(db);
        Require(store.TryRegisterLocalProject(project, root.Root.FullName, out _), "register isolated ordinary project");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");

        var older = store.CreateThread(project, "Fixture", "Pre-enrollment", Selection);
        Require(AutoSettlePolicy.TryRead(null, out var off) && !off.Enabled, "policy starts off");
        Require(AutoSettlePolicy.TryCreate(7, DateTimeOffset.UtcNow, off, out var enabled), "explicit local policy can be created");
        Require(store.TryWriteAutoSettlePolicy(null, enabled.Serialize()!), "the actual opt-in writer enrolls the fixture");
        var idle = store.CreateThread(project, "Fixture", "Eligible idle conversation", Selection);
        var completed = store.CreateThread(project, "Fixture", "Completed idle conversation", Selection);
        store.AppendTurn(completed.ThreadId, "Synthetic prompt.", "Synthetic answer.", Selection);
        var current = store.CreateThread(project, "Fixture", "Currently open conversation", Selection);
        var protectedDraft = store.CreateThread(project, "Fixture", "Draft conversation", Selection);
        store.WriteComposerDraft(protectedDraft.ThreadId, "Keep this draft.");
        var protectedPinned = store.CreateThread(project, "Fixture", "Pinned conversation", Selection);
        var normal = new ThreadUiState(false, false, false, null, true, null, null, null);
        store.WriteThreadUiStates([
            KeyValuePair.Create(older.ThreadId, normal),
            KeyValuePair.Create(idle.ThreadId, normal),
            KeyValuePair.Create(completed.ThreadId, normal),
            KeyValuePair.Create(current.ThreadId, normal),
            KeyValuePair.Create(protectedDraft.ThreadId, normal),
            KeyValuePair.Create(protectedPinned.ThreadId, normal with { IsPinned = true })
        ]);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, ActiveThread = store.GetThread(current.ThreadId) };
        // Normal turn completion stamps the UI and SQLite separately; reproduce
        // that same-owner timestamp difference without launching a provider.
        var completedIndex = vm.Threads.ToList().FindIndex(thread => thread.ThreadId == completed.ThreadId);
        Require(completedIndex >= 0 && vm.Threads[completedIndex].LastActivityAt is not null, "completed owner is loaded");
        vm.Threads[completedIndex] = vm.Threads[completedIndex] with
        { LastActivityAt = vm.Threads[completedIndex].LastActivityAt!.Value.AddTicks(-17) };
        Require(vm.ActiveThread?.ThreadId == current.ThreadId &&
            vm.Threads.Any(thread => thread.ThreadId == idle.ThreadId) &&
            !vm.IsStaticPreview, "actual synthetic desktop owner and candidate are mounted");
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Content = sidebar, Width = 420, Height = 850 };
        try
        {
            window.Show(); window.Activate(); Pump(100);
            var now = DateTimeOffset.UtcNow.AddDays(8);
            Require(vm.RunLocalAutoSettleSweep(now) == 0 &&
                !peer.ReadThreadUiStates()[idle.ThreadId].IsSettled,
                "before the actual desktop timer starts no automatic settlement is admitted");
            vm.StartLocalScheduledTasks();
            vm.StartLocalAutoSettle();
            // No schedule database exists for an ordinary fresh installation.
            // The sweep must not create one to establish eligibility.
            Require(!File.Exists(db + ".schedules.db"), "fixture has no existing scheduled task catalog");
            var applied = 0;
            for (var i = 0; i < 8 && (!peer.ReadThreadUiStates()[idle.ThreadId].IsSettled ||
                !peer.ReadThreadUiStates()[completed.ThreadId].IsSettled); i++)
                applied += vm.RunLocalAutoSettleSweep(now);
            Require(applied == 2 && peer.ReadThreadUiStates()[idle.ThreadId].IsSettled &&
                peer.ReadThreadUiStates()[completed.ThreadId].IsSettled &&
                vm.Threads.Single(thread => thread.ThreadId == idle.ThreadId).IsSettled &&
                vm.Threads.Single(thread => thread.ThreadId == completed.ThreadId).IsSettled &&
                vm.SettledThreads.Any(row => row.Thread.ThreadId == idle.ThreadId) &&
                vm.SettledThreads.Any(row => row.Thread.ThreadId == completed.ThreadId),
                "the actual desktop sweep durably settles and projects exactly two eligible idle owners, including a divergent UI completion stamp");
            Require(vm.ActiveThread?.ThreadId == current.ThreadId &&
                !peer.ReadThreadUiStates()[current.ThreadId].IsSettled &&
                !peer.ReadThreadUiStates()[older.ThreadId].IsSettled &&
                !peer.ReadThreadUiStates()[protectedPinned.ThreadId].IsSettled &&
                !peer.ReadThreadUiStates()[protectedDraft.ThreadId].IsSettled &&
                peer.ReadComposerDraft(protectedDraft.ThreadId) == "Keep this draft." &&
                !File.Exists(db + ".schedules.db"),
                "current owner, pre-enrollment history, pin, draft and absent scheduled catalog remain untouched");
            Require(vm.RunLocalAutoSettleSweep(now) == 0, "repeat sweep never claims the completed owner twice");
            Require(AutoSettlePolicy.TryCreate(null, now, enabled, out var disabled) &&
                peer.TryWriteAutoSettlePolicy(enabled.Serialize(), disabled.Serialize()!), "peer disables exact policy");
            Require(vm.RunLocalAutoSettleSweep(now) == 0 && vm.RunLocalAutoSettleSweep(now.AddDays(1)) == 0,
                "fresh persisted OFF retires the actual timer and prevents further sweeps");
            vm.StopLocalAutoSettle();
            Require(vm.RunLocalAutoSettleSweep(now.AddDays(2)) == 0, "closed desktop host cannot settle");
            Console.WriteLine("Native auto-settle desktop scheduler accepted: explicit enrollment, actual foreground sweep and sidebar, protected owners, no schedule side effect, OFF and close retirement.");
        }
        finally
        {
            vm.StopLocalAutoSettle();
            vm.StopLocalScheduledTasks();
            vm.CloseOrchestration();
            window.Close();
        }
    }
}
