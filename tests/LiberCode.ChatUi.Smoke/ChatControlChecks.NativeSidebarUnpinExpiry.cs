using System.Diagnostics;
using System.Reflection;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarUnpinExpiry()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-sidebar-unpin-expiry";
        const string unchangedDraft = "Keep the selected neighbor draft.";
        using var fixture = new TempInspectorFindDirectory();
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        store.WriteSetting("project.location:" + project, fixture.Root.FullName);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        var thread = store.CreateThread(project, "Fixture", "Pinned expiry owner", Selection);
        var neighbor = store.CreateThread(project, "Fixture", "Selected neighbor", Selection);
        store.WriteComposerDraft(neighbor.ThreadId, unchangedDraft);
        var workspace = new MainWindowViewModel(store) { IsSidebarOpen = true, ActiveThread = store.GetThread(neighbor.ThreadId) };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
        workspace.SetPinned(workspace.Threads.Single(row => row.ThreadId == thread.ThreadId), true);
        var initial = reader.ReadThreadUiStates()[thread.ThreadId];

        using var witness = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db }.ToString());
        witness.Open();
        using (var seedWitness = witness.CreateCommand())
        {
            seedWitness.CommandText = """
                CREATE TABLE fixture_pin_transitions (owner TEXT NOT NULL, was INTEGER NOT NULL, now INTEGER NOT NULL);
                CREATE TRIGGER fixture_pin_transition AFTER UPDATE ON thread_ui_state
                WHEN OLD.is_pinned <> NEW.is_pinned
                BEGIN
                  INSERT INTO fixture_pin_transitions VALUES(NEW.thread_id, OLD.is_pinned, NEW.is_pinned);
                END;
                """;
            seedWitness.ExecuteNonQuery();
        }
        var sidebar = new WorkspaceSidebar { DataContext = workspace };
        var window = new Window { Content = sidebar, Width = 420, Height = 850 };
        try
        {
            window.Show(); window.Activate();
            Button? unpin = null;
            WaitFor(() => window.IsActive && (unpin = sidebar.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(x => x.IsEffectivelyVisible && x.Classes.Contains("unpinAction") &&
                    x.Bounds.Width > 0 && x.Bounds.Height > 0 && x.DataContext is ThreadRow row &&
                    row.Thread.ThreadId == thread.ThreadId)) is not null, "the actual pinned row shows its own unpin action");
            var pointer = Center(unpin!, window);
            Require(window.InputHitTest(pointer) is Visual hit &&
                (ReferenceEquals(hit, unpin) || unpin!.IsVisualAncestorOf(hit)) &&
                initial.IsPinned && PinTransitions().Count == 0,
                "the physical unpin button and independently read pinned baseline are exact");
            var elapsed = Stopwatch.StartNew();
            Click(window, unpin!);

            WaitFor(() => UndoButton() is { IsEffectivelyEnabled: true, CommandParameter: string } &&
                reader.ReadThreadUiStates()[thread.ThreadId] == (initial with { IsPinned = false }) &&
                PinTransitions().SequenceEqual([(thread.ThreadId, 1L, 0L)]),
                "real unpin changes only the exact durable pin and offers a visible native Undo token");
            var live = UndoButton()!;
            var captured = live.Command ?? throw new InvalidOperationException("The mounted Undo has no command.");
            var token = live.CommandParameter as string ?? throw new InvalidOperationException("The mounted Undo has no token.");
            var dismiss = (ICommand)typeof(MainWindowViewModel).GetProperty("DismissSidebarUnpinUndoCommand")!.GetValue(workspace)!;
            Require(WindowDataIntact() && elapsed.Elapsed.TotalSeconds < 3.5, "notice starts well before expiry without changing the adjacent owner");
            Console.WriteLine("Native unpin expiry preflight: physical unpin produces exactly one durable transition and a capturable native Undo.");

            // A premature timer is not proof of parity. The real native
            // dispatcher is pumped; neither clock nor expiry is injected.
            PauseUntil(TimeSpan.FromSeconds(4.4));
            Require(UndoButton() is { } beforeDeadline && Equals(beforeDeadline.CommandParameter, token) &&
                PinTransitions().SequenceEqual([(thread.ThreadId, 1L, 0L)]),
                "the same real action is still available before the five-second deadline");
            TimeSpan? disappeared = null;
            while (elapsed.Elapsed < TimeSpan.FromSeconds(6.3) && disappeared is null)
            {
                TimerSlice();
                if (UndoButton() is null) disappeared = elapsed.Elapsed;
            }
            // Do not replace this with an artificial click of a hidden button:
            // T3 explicitly calls the previously saved callback after expiry.
            captured.Execute(token);
            dismiss.Execute(token);
            captured.Execute(token);
            Pump(230);
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            Require(disappeared is { } at && at >= TimeSpan.FromSeconds(4.8) &&
                UndoButton() is null && reopened.ReadThreadUiStates()[thread.ThreadId] == (initial with { IsPinned = false }) &&
                PinTransitions().SequenceEqual([(thread.ThreadId, 1L, 0L)]),
                "W1202 red: five-second expiry must dismiss the mounted unpin Undo and invalidate its captured callback");
            Require(WindowDataIntact() && reopened.ReadComposerDraft(neighbor.ThreadId) == unchangedDraft &&
                reopened.GetThread(thread.ThreadId)!.Turns.Count == 0 && reopened.ReadComposerQueue().Count == 0,
                "a stale Undo never moves the current owner, sends, enqueues or rewrites the unchanged adjacent draft");
            Console.WriteLine("Native unpin expiry accepted: actual timeout retires the notice and captured Undo cannot add a pin transition.");

            static void TimerSlice()
            {
                // The headless render pump doesn't drive DispatcherTimers.
                using var wake = new CancellationTokenSource(TimeSpan.FromMilliseconds(32));
                Avalonia.Threading.Dispatcher.UIThread.MainLoop(wake.Token);
                Pump(1);
            }

            void PauseUntil(TimeSpan threshold)
            {
                while (elapsed.Elapsed < threshold) TimerSlice();
            }

            Button? UndoButton() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "SidebarUndoUnpin" && button.IsEffectivelyVisible && button.Bounds.Height > 0);
            bool WindowDataIntact() => workspace.ActiveThread?.ThreadId == neighbor.ThreadId &&
                reader.ReadComposerDraft(neighbor.ThreadId) == unchangedDraft && reader.ReadComposerQueue().Count == 0;

            List<(string Owner, long Was, long Now)> PinTransitions()
            {
                using var cmd = witness.CreateCommand();
                cmd.CommandText = "SELECT owner, was, now FROM fixture_pin_transitions ORDER BY rowid;";
                using var rows = cmd.ExecuteReader();
                var list = new List<(string, long, long)>();
                while (rows.Read()) list.Add((rows.GetString(0), rows.GetInt64(1), rows.GetInt64(2)));
                return list;
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
        }
    }
}
