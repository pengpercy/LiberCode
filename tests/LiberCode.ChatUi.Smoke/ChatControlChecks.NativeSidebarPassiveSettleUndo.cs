using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarPassiveSettleUndo()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "settle-undo", draft = "Keep this foreground draft";
        var deadline = new DateTimeOffset(2099, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var root = Directory.CreateTempSubdirectory("lc-passive-settle-undo-");
        var database = Path.Combine(root.FullName, "fixture.db");
        try
        {
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root.CreateSubdirectory("checkout").FullName);
            var before = store.CreateThread(project, "Fixture", "Pinned before", Selection);
            var target = store.CreateThread(project, "Fixture", "Passive settle target", Selection);
            var after = store.CreateThread(project, "Fixture", "Pinned after", Selection);
            var foreground = store.CreateThread(project, "Fixture", "Keep active", Selection);
            var saved = new ThreadUiState(true, false, false, deadline, true, 17, null, null);
            var left = saved with { SnoozedUntil = null, SortIndex = 10 };
            var right = saved with { SnoozedUntil = null, SortIndex = 30 };
            store.WriteThreadUiStates([new(before.ThreadId, left), new(target.ThreadId, saved), new(after.ThreadId, right)]);
            store.WriteComposerDraft(foreground.ThreadId, draft);
            AuditSql("""
                CREATE TABLE witness_ui_writes(thread_id TEXT NOT NULL);
                CREATE TRIGGER witness_write_update AFTER UPDATE ON thread_ui_state BEGIN
                    INSERT INTO witness_ui_writes(thread_id) VALUES(NEW.thread_id);
                END;
                CREATE TRIGGER witness_write_insert AFTER INSERT ON thread_ui_state BEGIN
                    INSERT INTO witness_ui_writes(thread_id) VALUES(NEW.thread_id);
                END;
                """);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            ThreadUiState State() => observer.ReadThreadUiStates()[target.ThreadId];
            int Writes() => Convert.ToInt32(AuditSql("SELECT count(*) FROM witness_ui_writes WHERE thread_id = $target;", target.ThreadId));
            var vm = new MainWindowViewModel(store) { ActiveThread = foreground, IsSidebarOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1180, Height = 820, DataContext = vm };
            window.Show();
            window.Activate();
            try
            {
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var snoozed = sidebar.FindControl<ItemsControl>("SnoozedShelfRows")!;
                Button? Target() => snoozed.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.IsEffectivelyVisible &&
                    b.Classes.Contains("threadRow") && b.DataContext is ThreadRow r && r.Thread.ThreadId == target.ThreadId);
                if (Target() is null) Click(window, sidebar.FindControl<ToggleButton>("SnoozedShelfHeader")!);
                WaitFor(() => Target() is { IsEffectivelyEnabled: true } && State() == saved && vm.ActiveThread?.ThreadId == foreground.ThreadId,
                    "actual mounted snoozed row owns an exact passive pinned/deadline snapshot");
                var baselineWrites = Writes();
                var row = Target()!;
                row.BringIntoView();
                WaitFor(() => window.InputHitTest(Center(row, window)) is Visual hit &&
                    (ReferenceEquals(hit, row) || row.IsVisualAncestorOf(hit)), "the native snoozed row owns the context pointer hit");
                var point = Center(row, window);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                Pump(100);
                var menu = window.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>().Single(m => m.IsOpen);
                var settle = menu.Items.OfType<MenuItem>().Single(m => m.Header is "收尾" or "Settle");
                var host = TopLevel.GetTopLevel(settle)!;
                var action = settle.TranslatePoint(new Point(settle.Bounds.Width / 2, settle.Bounds.Height / 2), host)!.Value;
                host.MouseMove(action);
                host.MouseDown(action, MouseButton.Left);
                host.MouseUp(action, MouseButton.Left);
                WaitFor(() => State() is { IsSettled: true, IsPinned: false, SnoozedUntil: null } && Target() is null &&
                    Writes() == baselineWrites + 1 && vm.ActiveThread?.ThreadId == foreground.ThreadId,
                    "actual passive native Settle committed once without moving foreground");
                Button? Undo() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.Name == "SidebarUndoSettle" && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
                WaitFor(() => Undo() is not null, "W1052 red: actual passive Settle must offer an owned one-shot Undo notice.");
                var undo = Undo()!;
                Require(sidebar.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Name == "SidebarSettleNotice" &&
                    t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text)), "real Settle notice shows its undo action");
                Click(window, undo);
                WaitFor(() => State() == saved && Writes() == baselineWrites + 2 && Undo() is null,
                    "one actual Undo restores the exact pin rank and original UTC snooze deadline then consumes notice");
                undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(125);
                var states = observer.ReadThreadUiStates();
                Require(Writes() == baselineWrites + 2 && State() == saved && states[before.ThreadId] == left && states[after.ThreadId] == right &&
                    vm.ActiveThread?.ThreadId == foreground.ThreadId && observer.ReadComposerDraft(foreground.ThreadId) == draft &&
                    observer.ListThreads().All(t => t.Turns.Count == 0) && Undo() is null,
                    "repeated stale notice changes no UI-state row, neighbors, foreground draft, or conversation");
                Console.WriteLine("Native passive Settle Undo: exact pin placement and snooze return once; foreground and neighbors stay unchanged.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }

        object? AuditSql(string query, string? target = null)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = query;
            if (target is not null) command.Parameters.AddWithValue("$target", target);
            return target is null ? command.ExecuteNonQuery() : command.ExecuteScalar();
        }
    }
}
