using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Supplemental native showThreadUndoNotice.test.ts:37 state-only
    // invalidation. The actual main editor and shortcut, not a direct
    // callback, show that the obsolete offer must not consume Ctrl+Z.
    internal static void NativeUnpinUndoStateRetirement()
    {
        using var directory = new TempInspectorFindDirectory();
        var path = Path.Combine(directory.Root.FullName, "unpin-retire.db");
        var project = Guid.NewGuid().ToString("N");
        using var store = new SqliteOrchestrationEngine(path);
        Require(store.TryRegisterLocalProject(project, directory.Root.FullName, out _),
            "actual isolated local project owner");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        var global = store.ReadSetting(AutoSettlePolicy.SettingKey);
        var foreground = store.CreateThread(project, "Fixture", "Independent editor", Selection);
        var a = store.CreateThread(project, "Fixture", "Pinned A", Selection);
        var b = store.CreateThread(project, "Fixture", "Unrelated B", Selection);
        var c = store.CreateThread(project, "Fixture", "Pinned C", Selection);
        store.WriteThreadUiStates([
            KeyValuePair.Create(foreground.ThreadId, new ThreadUiState(false, false, false, null, true, 0, null, null)),
            KeyValuePair.Create(a.ThreadId, new ThreadUiState(false, false, false, null, true, 10, null, null)),
            KeyValuePair.Create(b.ThreadId, new ThreadUiState(false, false, false, null, true, 20, null, null)),
            KeyValuePair.Create(c.ThreadId, new ThreadUiState(false, false, false, null, true, 30, null, null))
        ]);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        var workspace = new MainWindowViewModel(store) { ActiveThread = foreground, IsSidebarOpen = true };
        workspace.Settings.StopProviderBackgroundRefresh();
        workspace.SetPinned(Current(a.ThreadId), true);
        workspace.SetPinned(Current(c.ThreadId), true);
        var baseline = peer.ReadThreadUiStates();
        Require(baseline[a.ThreadId].IsPinned && baseline[c.ThreadId].IsPinned &&
            !baseline[b.ThreadId].IsPinned && !baseline[foreground.ThreadId].IsPinned,
            "actual native fixture starts with two independently pinned rows");
        using var audit = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        audit.Open();
        using (var witness = audit.CreateCommand())
        {
            witness.CommandText = """
                CREATE TABLE fixture_unpin_state_writes(thread_id TEXT NOT NULL);
                CREATE TRIGGER fixture_unpin_update AFTER UPDATE ON thread_ui_state
                    BEGIN INSERT INTO fixture_unpin_state_writes VALUES(NEW.thread_id); END;
                CREATE TRIGGER fixture_unpin_insert AFTER INSERT ON thread_ui_state
                    BEGIN INSERT INTO fixture_unpin_state_writes VALUES(NEW.thread_id); END;
                CREATE TRIGGER fixture_unpin_delete AFTER DELETE ON thread_ui_state
                    BEGIN INSERT INTO fixture_unpin_state_writes VALUES(OLD.thread_id); END;
                """;
            witness.ExecuteNonQuery();
        }
        var window = new MainWindow { Width = 1320, Height = 850, DataContext = workspace };
        try
        {
            window.Show(); window.Activate(); Pump(250);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var input = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Require(window.IsActive && workspace.ActiveThread?.ThreadId == foreground.ThreadId &&
                workspace.Providers.Count == 0 && input.Focus() && input.IsFocused &&
                string.IsNullOrEmpty(input.Text), "actual native main editor owns independent foreground");
            window.KeyTextInput("before");
            Pump(120);
            Require(Draft("before"), "physical native text insertion creates independent editor Undo history");

            var first = Unpin(a.ThreadId);
            var observed = Current(a.ThreadId);
            var durableReceipt = Receipt(a.ThreadId);
            var aWrites = Writes(a.ThreadId);
            var bWrites = Writes(b.ThreadId);
            var cWrites = Writes(c.ThreadId);
            var foregroundWrites = Writes(foreground.ThreadId);
            Require(!string.IsNullOrEmpty(durableReceipt) && Draft("before") &&
                Same(State(a.ThreadId), baseline[a.ThreadId] with { IsPinned = false }) &&
                workspace.HasSidebarUnpinUndo && Notice()?.CommandParameter as string == first.Token,
                "physical unpin owns exact visible token and independent native prior edit");
            Console.WriteLine("Native Unpin state-retirement preflight: physical Unpin A, durable capability and visible token, independent prior editor text.");

            // Both Snooze calls use the existing public native route. The
            // unrelated owner's write must not dismiss A; A's own new state
            // does invalidate its actual persistent one-shot capability.
            var bDue = DateTimeOffset.UtcNow.AddHours(1);
            var bNext = baseline[b.ThreadId] with { SnoozedUntil = bDue };
            workspace.Snooze(Current(b.ThreadId), bDue);
            WaitFor(() => Same(State(b.ThreadId), bNext) && workspace.IsSnoozed(Current(b.ThreadId)),
                "actual unrelated Snooze B reached durable state and mounted projection");
            Pump(45);
            Require(Writes(b.ThreadId) == bWrites + 1 && Receipt(a.ThreadId) == durableReceipt &&
                Writes(a.ThreadId) == aWrites && ReferenceEquals(Current(a.ThreadId), observed) &&
                workspace.SidebarUnpinUndoToken == first.Token && Notice()?.CommandParameter as string == first.Token &&
                workspace.HasSidebarUnpinUndo && Draft("before"),
                "unrelated owner's actual write preserves exact A capability and notice");
            var aDue = DateTimeOffset.UtcNow.AddHours(2);
            var aNext = baseline[a.ThreadId] with { IsPinned = false, SnoozedUntil = aDue };
            workspace.Snooze(Current(a.ThreadId), aDue);
            WaitFor(() => Same(State(a.ThreadId), aNext) && workspace.IsSnoozed(Current(a.ThreadId)) &&
                Receipt(a.ThreadId) is null, "actual same-owner Snooze A invalidates its durable Unpin receipt");
            Pump(45);
            Require(Writes(a.ThreadId) == aWrites + 1 && Writes(b.ThreadId) == bWrites + 1 &&
                Same(State(b.ThreadId), bNext) && Same(State(c.ThreadId), baseline[c.ThreadId]) &&
                Same(State(foreground.ThreadId), baseline[foreground.ThreadId]) &&
                ReferenceEquals(Current(a.ThreadId), observed) && Draft("before") &&
                first.Age.Elapsed < TimeSpan.FromSeconds(3),
                "same-owner durable state changed without replacing ThreadRecord or waiting for expiry");

            // Observe both possible pre-key projections, then ALWAYS send
            // the same actual physical Ctrl+Z. The old red is not simply a
            // missing notice assertion: it must consume the editor's edit.
            var staleVisible = workspace.HasSidebarUnpinUndo &&
                workspace.SidebarUnpinUndoToken == first.Token && Notice()?.CommandParameter as string == first.Token;
            var retired = !workspace.HasSidebarUnpinUndo &&
                workspace.SidebarUnpinUndoToken is null && Notice() is null;
            Require(staleVisible || retired, "exact stale token either remains displayed or has retired");
            Console.WriteLine($"Native Unpin state-retirement invalidation preflight: durable A receipt deleted, same ThreadRecord, unrelated B preserved; staleVisible={staleVisible}, retired={retired}, under3s=True.");
            Undo();
            var unchangedState = Writes(a.ThreadId) == aWrites + 1 && Writes(b.ThreadId) == bWrites + 1 &&
                Writes(c.ThreadId) == cWrites && Writes(foreground.ThreadId) == foregroundWrites &&
                Same(State(a.ThreadId), aNext) && Same(State(b.ThreadId), bNext) &&
                Same(State(c.ThreadId), baseline[c.ThreadId]) && Same(State(foreground.ThreadId), baseline[foreground.ThreadId]) &&
                Receipt(a.ThreadId) is null && !workspace.HasSidebarUnpinUndo &&
                workspace.SidebarUnpinUndoToken is null && Notice() is null &&
                workspace.ActiveThread?.ThreadId == foreground.ThreadId && first.Age.Elapsed < TimeSpan.FromSeconds(3);
            if (staleVisible && Draft("before") && unchangedState)
                Console.WriteLine("Native Unpin state-retirement old outcome: durable capability gone, stale visible token swallowed actual physical Ctrl+Z, original editor text remains.");
            Require(retired && Draft("") && unchangedState,
                "invalidated Unpin notice must retire immediately and physical Ctrl+Z must reach the native editor");
            Console.WriteLine("Native Unpin state-retirement guard accepted: same-owner Snooze retires only stale token before actual editor Undo; exact snoozed state preserved.");

            // A retained command handle to the old UI token is not new
            // authority, either with no claim or after a fresh offer.
            first.Command.Execute(first.Token);
            Require(!workspace.HasSidebarUnpinUndo && Notice() is null && Draft("") &&
                Writes(a.ThreadId) == aWrites + 1 && Same(State(a.ThreadId), aNext),
                "captured old relay token cannot act after retirement");
            window.KeyTextInput("fresh prior edit");
            Pump(120);
            Require(Draft("fresh prior edit"), "new actual prior editor edit before a fresh valid unpin");
            var fresh = Unpin(c.ThreadId);
            Require(fresh.Token != first.Token && !string.IsNullOrEmpty(Receipt(c.ThreadId)) &&
                Same(State(c.ThreadId), baseline[c.ThreadId] with { IsPinned = false }) &&
                Writes(c.ThreadId) == cWrites + 1 && Draft("fresh prior edit"),
                "fresh physical Unpin C establishes its own exact independent capability");
            var freshReceipt = Receipt(c.ThreadId);
            first.Command.Execute(first.Token);
            Require(workspace.SidebarUnpinUndoToken == fresh.Token && Notice()?.CommandParameter as string == fresh.Token &&
                Receipt(c.ThreadId) == freshReceipt && Same(State(c.ThreadId), baseline[c.ThreadId] with { IsPinned = false }) &&
                Writes(c.ThreadId) == cWrites + 1 && Same(State(a.ThreadId), aNext) && Same(State(b.ThreadId), bNext) &&
                fresh.Age.Elapsed < TimeSpan.FromSeconds(3),
                "stale relay token cannot consume or restore the new valid claim");
            Undo();
            Require(Draft("fresh prior edit") && Same(State(c.ThreadId), baseline[c.ThreadId]) &&
                Writes(c.ThreadId) == cWrites + 2 && Receipt(c.ThreadId) is null &&
                !workspace.HasSidebarUnpinUndo && workspace.SidebarUnpinUndoToken is null && Notice() is null &&
                Same(State(a.ThreadId), aNext) && Same(State(b.ThreadId), bNext) &&
                Writes(a.ThreadId) == aWrites + 1 && Writes(b.ThreadId) == bWrites + 1 &&
                fresh.Age.Elapsed < TimeSpan.FromSeconds(3),
                "fresh live physical Ctrl+Z restores only C pin and leaves native editor untouched");
            Undo();
            Require(Draft("") && Same(State(c.ThreadId), baseline[c.ThreadId]) &&
                Same(State(a.ThreadId), aNext) && Same(State(b.ThreadId), bNext) &&
                Same(State(foreground.ThreadId), baseline[foreground.ThreadId]) &&
                Writes(a.ThreadId) == aWrites + 1 && Writes(b.ThreadId) == bWrites + 1 &&
                Writes(c.ThreadId) == cWrites + 2 && Writes(foreground.ThreadId) == foregroundWrites &&
                peer.ListThreads().All(thread => thread.Turns.Count == 0) &&
                peer.ReadComposerQueue().Count == 0 && workspace.Attachments.Count == 0 &&
                peer.ReadSetting(AutoSettlePolicy.SettingKey) == global,
                "next genuine editor Undo and exact durable owners show no extra pin, provider, send, queue, or policy effect");
            Console.WriteLine("Native Unpin state-retirement accepted: unrelated owner preserved, stale same-owner receipt never consumes editor Ctrl+Z, stale relay no-op, fresh physical claim restores only exact C.");

            bool Draft(string text) => input.IsFocused && (input.Text ?? "") == text &&
                workspace.ComposerText == text && workspace.ActiveThread?.ThreadId == foreground.ThreadId;
            Button? Notice() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "SidebarUndoUnpin" && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                button.Bounds.Height > 0);
            bool Hit(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2,
                control.Bounds.Height / 2), window) is { } point && window.InputHitTest(point) is Visual hit &&
                (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));
            (string Token, ICommand Command, Stopwatch Age) Unpin(string id)
            {
                Require(Same(State(id), baseline[id]), "exact originally pinned durable state before physical action");
                Button? action = null;
                WaitFor(() => (action = sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("unpinAction") &&
                    button.Bounds is { Width: > 0, Height: > 0 } &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == id)) is not null,
                    "exact real unpin icon materialized");
                var actualAction = action ?? throw new InvalidOperationException("exact real unpin icon materialized");
                actualAction.BringIntoView();
                WaitFor(() => actualAction.IsEffectivelyEnabled && Hit(actualAction), "real unpin icon owns actual pointer hit");
                var timer = Stopwatch.StartNew();
                Click(window, actualAction);
                WaitFor(() => Same(State(id), baseline[id] with { IsPinned = false }) &&
                    Notice()?.CommandParameter is string && !string.IsNullOrEmpty(Receipt(id)),
                    "actual physical unpin commits one exact pin change and presents visible one-shot token");
                var notice = Notice()!;
                Require(notice.Command is not null && input.Focus() && input.IsFocused &&
                    workspace.ActiveThread?.ThreadId == foreground.ThreadId && timer.Elapsed < TimeSpan.FromSeconds(3),
                    "unpin leaves the original main editor focused while native token is live");
                return ((string)notice.CommandParameter!, notice.Command!, timer);
            }
            void Undo()
            {
                Require(input.IsKeyboardFocusWithin && window.IsActive, "actual physical Mod+Z originates in real focused main editor");
                window.KeyPress(Key.Z, mod, PhysicalKey.Z, "z");
                window.KeyRelease(Key.Z, mod, PhysicalKey.Z, "z");
                Pump(180);
            }
        }
        finally
        {
            workspace.StopLocalAutoSettle();
            workspace.StopLocalScheduledTasks();
            if (window.IsVisible) window.Close();
            workspace.CloseOrchestration();
        }

        ThreadRecord Current(string id) => workspace.Threads.Single(thread => thread.ThreadId == id);
        ThreadUiState State(string id) => peer.ReadThreadUiStates()[id];
        string? Receipt(string id) => peer.ReadSetting("sidebar.passiveSettleReceipt:" + id);
        static bool Same(ThreadUiState? left, ThreadUiState? right) => left == right &&
            (left?.SnoozedUntil is not { } deadline || right?.SnoozedUntil is { } other && deadline.EqualsExact(other));
        int Writes(string id)
        {
            using var command = audit.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM fixture_unpin_state_writes WHERE thread_id=$id;";
            command.Parameters.AddWithValue("$id", id);
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }
}
