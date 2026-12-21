using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarExplicitReturnReceipt()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-native-sidebar-return-");
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.CreateSubdirectory("empty").FullName);
            var db = Path.Combine(fixture.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:local", fixture.CreateSubdirectory("local").FullName);
            var source = store.CreateThread("local", "Local", "Settled conversation", Selection);
            var pinned = store.CreateThread("local", "Local", "Pinned conversation", Selection);
            var active = store.CreateThread("local", "Local", "Active conversation", Selection);
            var settledAt = DateTimeOffset.UtcNow.AddHours(-2);
            var sourceState = new ThreadUiState(false, true, false, null, false, 30, "keep", null)
                { SettledAt = settledAt };
            store.WriteThreadUiStates([
                new(source.ThreadId, sourceState),
                new(pinned.ThreadId, new(true, false, false, null, false, 20, null, null)),
                new(active.ThreadId, new(false, false, false, null, false, 10, null, null))
            ]);
            store.WriteComposerDraft(source.ThreadId, "Keep the unsent draft");
            var before = store.ReadThreadUiStates();
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            Require(peer.ReadSidebarReopenedAt(source.ThreadId) is null,
                "an already-settled conversation starts without a return receipt");
            var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, IsSettledSectionOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var sidebar = new WorkspaceSidebar { DataContext = vm };
            var window = new Window { Width = 390, Height = 900, Content = sidebar };
            try
            {
                window.Show();
                Pump(250);
                var selectionBefore = vm.ActiveThread?.ThreadId;
                string[] OtherActiveOrder() => vm.VisibleRecentThreads.Select(row => row.Thread.ThreadId)
                    .Where(id => id != source.ThreadId).ToArray();
                var otherOrderBefore = OtherActiveOrder();
                Require(otherOrderBefore.SequenceEqual([pinned.ThreadId, active.ThreadId]),
                    "the baseline has pinned precedence over the ordinary Active row");
                var shelf = sidebar.FindControl<ItemsControl>("SettledShelfRows")!;
                bool OwnsSource(Button b) => b.DataContext is ThreadRow row && row.Thread.ThreadId == source.ThreadId;
                Button? VisibleButton(string cls) => shelf.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(b => b.Classes.Contains(cls) && b.IsEffectivelyVisible &&
                        b.IsEffectivelyEnabled && b.IsArrangeValid && b.Bounds.Width > 0 && b.Bounds.Height > 0 &&
                        OwnsSource(b));

                WaitFor(() => VisibleButton("threadRow") is not null,
                    "the native expanded Settled shelf shows the exact source row");
                window.MouseMove(Center(VisibleButton("threadRow")!, window));
                WaitFor(() => VisibleButton("undoSettle") is { } button &&
                    ReferenceEquals((window.InputHitTest(Center(button, window)) as Avalonia.Visual)?
                        .FindAncestorOfType<Button>(includeSelf: true), button),
                    "hover reveals the source restore action, and its center has a genuine window hit");

                var restore = VisibleButton("undoSettle")!;
                var point = Center(restore, window);
                var notBefore = DateTimeOffset.UtcNow;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                WaitFor(() => vm.VisibleRecentThreads.Any(row => row.Thread.ThreadId == source.ThreadId) &&
                    vm.VisibleSettledThreads.All(row => row.Thread.ThreadId != source.ThreadId),
                    "clicking the visible restore button returns exactly this conversation to Active");
                var notAfter = DateTimeOffset.UtcNow;
                var reopened = peer.ReadSidebarReopenedAt(source.ThreadId);
                Require(reopened.HasValue && reopened.Value >= notBefore && reopened.Value <= notAfter &&
                    reopened.Value != settledAt,
                    "the explicit restore persists its own receipt within the real click window, not the old settled time");
                var matching = peer.GetEvents(source.ThreadId).Where(e => e.EventType == "thread.reopened_locally").ToArray();
                Require(matching.Length == 1 && matching[0].OccurredAt == reopened,
                    "one real click emits exactly one typed durable receipt");
                var after = peer.ReadThreadUiStates();
                Require(after[source.ThreadId] == (before[source.ThreadId] with { IsSettled = false, SettledAt = null }) &&
                    after[pinned.ThreadId] == before[pinned.ThreadId] && after[active.ThreadId] == before[active.ThreadId] &&
                    peer.ReadSidebarReopenedAt(pinned.ThreadId) is null &&
                    peer.ReadSidebarReopenedAt(active.ThreadId) is null &&
                    peer.ReadComposerDraft(source.ThreadId) == "Keep the unsent draft" &&
                    peer.GetThread(source.ThreadId)!.Turns.Count == 0 && peer.ReadComposerQueue().Count == 0 &&
                    vm.ActiveThread?.ThreadId == selectionBefore && OtherActiveOrder().SequenceEqual(otherOrderBefore),
                    "restoring preserves draft, current selection, and other rows' pinned order without sending");
                using var fresh = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                Require(fresh.ReadSidebarReopenedAt(source.ThreadId) == reopened &&
                    fresh.ReadThreadUiStates()[source.ThreadId] == after[source.ThreadId],
                    "a newly opened SQLite reader sees both parts of the restore");
                Console.WriteLine("Native sidebar explicit return: physical restore, one persisted receipt, unchanged selection and other rows.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            fixture.Delete(recursive: true);
        }
    }
}
