using System.Globalization;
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

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Independent native title-only regression adjacent to the frozen :650
    // metadata control. No real database, provider, project action or network.
    internal static void NativeSidebarRenamePreservePreference()
    {
        const string draft = "Independent foreground draft remains untouched.";
        const string edited = "Stale metadata: explicitly renamed";
        const string freshEdited = "Fresh control: explicitly renamed";
        using var directory = new TempInspectorFindDirectory();
        var path = Path.Combine(directory.Root.FullName, "rename-preference.db");
        var project = Guid.NewGuid().ToString("N");
        using var store = new SqliteOrchestrationEngine(path);
        Require(store.TryRegisterLocalProject(project, directory.Root.FullName, out _),
            "actual isolated native registered local project");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        Require(AutoSettlePolicy.TryRead(null, out var off) &&
            AutoSettlePolicy.TryCreate(1, DateTimeOffset.UtcNow.AddDays(-2), off, out var on) &&
            store.TryWriteAutoSettlePolicy(null, on.Serialize()!), "explicit synthetic local policy receipt");
        var global = store.ReadSetting(AutoSettlePolicy.SettingKey);
        var ordinary = new ThreadUiState(false, false, false, null, true, 19, "original branch", null);
        var foregroundState = ordinary with { SortIndex = 0, Branch = null };
        var freshState = ordinary with { SortIndex = 31, Branch = "fresh branch" };
        var target = Root("Original stale title", ordinary);
        var foreground = Root("Separate foreground", foregroundState);
        var control = Root("Original fresh control", freshState);
        store.WriteComposerDraft(foreground.ThreadId, draft);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        using var audit = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        audit.Open();
        using (var witness = audit.CreateCommand())
        {
            // Count all actual UI-state writes, even same-value broad updates.
            // The tiny witness table/triggers exist only in the disposable DB.
            witness.CommandText = """
                CREATE TABLE fixture_rename_ui_writes(thread_id TEXT NOT NULL);
                CREATE TRIGGER fixture_rename_insert AFTER INSERT ON thread_ui_state
                    BEGIN INSERT INTO fixture_rename_ui_writes VALUES(NEW.thread_id); END;
                CREATE TRIGGER fixture_rename_update AFTER UPDATE ON thread_ui_state
                    BEGIN INSERT INTO fixture_rename_ui_writes VALUES(NEW.thread_id); END;
                CREATE TRIGGER fixture_rename_delete AFTER DELETE ON thread_ui_state
                    BEGIN INSERT INTO fixture_rename_ui_writes VALUES(OLD.thread_id); END;
                """;
            witness.ExecuteNonQuery();
        }

        var vm = new MainWindowViewModel(store)
        { IsSidebarOpen = true, ActiveThread = store.GetThread(foreground.ThreadId) };
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 430, Height = 850, Content = sidebar };
        try
        {
            window.Show(); window.Activate();
            WaitFor(() => window.IsActive && vm.ActiveThread?.ThreadId == foreground.ThreadId &&
                vm.ComposerText == draft && vm.Providers.Count == 0 &&
                Row(target.ThreadId) is not null && Row(control.ThreadId) is not null,
                "actual mounted stale and control rows with independent foreground");
            var staleButton = Row(target.ThreadId)!;
            var staleRow = (ThreadRow)staleButton.DataContext!;
            Require(staleRow.Thread.Title == target.Title && vm.AutoSettleEnabled(staleRow.Thread) &&
                !vm.IsSnoozed(staleRow.Thread) && Same(State(target.ThreadId), ordinary),
                "initial mounted metadata and actual durable target agree exactly");

            // Independent exact production preference CAS, then a scoped
            // real typed peer state writer changes rank/branch/deadline. No
            // reload or refresh of the first host is allowed before rename.
            var beforePeer = Writes(target.ThreadId);
            Require(peer.TrySetSidebarAutoSettle(peer.GetThread(target.ThreadId)!, ordinary, false, out var disabled) &&
                Same(disabled, ordinary with { AutoSettleEnabled = false }) &&
                Writes(target.ThreadId) == beforePeer + 1,
                "real independent preference CAS writes only its target once");
            var future = DateTimeOffset.UtcNow.AddHours(2);
            var changed = ordinary with
            {
                AutoSettleEnabled = false, SortIndex = 71, Branch = "peer branch", SnoozedUntil = future
            };
            peer.WriteThreadUiStates([KeyValuePair.Create(target.ThreadId, changed)]);
            var rawDeadline = Scalar("SELECT snoozed_until FROM thread_ui_state WHERE thread_id=$id;", target.ThreadId);
            var peerWrites = Writes(target.ThreadId);
            var history = History(target.ThreadId);
            var transcript = Transcript(target.ThreadId);
            var foregroundWrites = Writes(foreground.ThreadId);
            var controlWrites = Writes(control.ThreadId);
            Require(peerWrites == beforePeer + 2 && Same(State(target.ThreadId), changed) &&
                rawDeadline == future.ToString("O", CultureInfo.InvariantCulture) &&
                !string.IsNullOrEmpty(history) && transcript is not null &&
                transcript.Contains("Inert prompt.", StringComparison.Ordinal) &&
                transcript.Contains("Inert answer.", StringComparison.Ordinal) &&
                ReferenceEquals(Row(target.ThreadId)?.DataContext, staleRow) &&
                vm.AutoSettleEnabled(staleRow.Thread) && !vm.IsSnoozed(staleRow.Thread) &&
                vm.ActiveThread?.ThreadId == foreground.ThreadId &&
                peer.ReadSetting(AutoSettlePolicy.SettingKey) == global,
                "actual independent peer commits the changed preference and metadata while first mounted row remains stale");
            Console.WriteLine("Native sidebar Rename preference preflight: actual mounted stale owner, independent exact opt-out and rank/branch/future deadline both committed, original row remains unchanged.");

            PhysicalRename(staleButton, target, edited);
            Require(peer.GetThread(target.ThreadId)?.Title == edited &&
                Row(target.ThreadId)?.DataContext is ThreadRow renamed && renamed.Thread.Title == edited &&
                renamed.Thread.ThreadId == target.ThreadId,
                "actual physical Rename commits exact authored title in durable and mounted owner");
            Console.WriteLine("Native sidebar Rename title preflight: physical popup Rename/Space, focused selected title, actual text input and Enter commit exact same-owner authored title.");
            if (Writes(target.ThreadId) == peerWrites + 1 && Same(State(target.ThreadId), ordinary) &&
                peer.ReadSetting(AutoSettlePolicy.SettingKey) == global)
                Console.WriteLine("Native sidebar Rename preference old outcome: exact title committed but stale lifecycle upsert overwrote independent peer state.");
            Require(Writes(target.ThreadId) == peerWrites && Same(State(target.ThreadId), changed) &&
                Scalar("SELECT snoozed_until FROM thread_ui_state WHERE thread_id=$id;", target.ThreadId) == rawDeadline,
                "title-only native Rename must not write or overwrite peer sidebar preferences");
            Require(History(target.ThreadId) == history && Transcript(target.ThreadId) == transcript &&
                Writes(foreground.ThreadId) == foregroundWrites && Writes(control.ThreadId) == controlWrites &&
                Same(State(foreground.ThreadId), foregroundState) && Same(State(control.ThreadId), freshState) &&
                peer.ReadComposerDraft(foreground.ThreadId) == draft && vm.ComposerText == draft &&
                vm.ActiveThread?.ThreadId == foreground.ThreadId && peer.ReadSetting(AutoSettlePolicy.SettingKey) == global,
                "peer lifecycle provenance, exact transcript, global policy and independent foreground remain untouched");
            Console.WriteLine("Native sidebar Rename preference guard accepted: no additional UI-state writes, exact peer opt-out/rank/branch/raw deadline retained with same-owner title.");

            var freshHistory = History(control.ThreadId);
            var freshTranscript = Transcript(control.ThreadId);
            Require(!string.IsNullOrEmpty(freshHistory) && freshTranscript is not null &&
                freshTranscript.Contains("Inert prompt.", StringComparison.Ordinal) &&
                freshTranscript.Contains("Inert answer.", StringComparison.Ordinal),
                "fresh control owns a real persisted transcript and history");
            PhysicalRename(Row(control.ThreadId)!, control, freshEdited);
            Require(peer.GetThread(control.ThreadId)?.Title == freshEdited &&
                Row(control.ThreadId)?.DataContext is ThreadRow freshRenamed && freshRenamed.Thread.Title == freshEdited &&
                Writes(control.ThreadId) == controlWrites && Same(State(control.ThreadId), freshState) &&
                History(control.ThreadId) == freshHistory && Transcript(control.ThreadId) == freshTranscript,
                "fresh same-owner physical Rename commits title only, no extra sidebar UI-state writes");
            Require(Writes(target.ThreadId) == peerWrites && Same(State(target.ThreadId), changed) &&
                Writes(foreground.ThreadId) == foregroundWrites && Same(State(foreground.ThreadId), foregroundState) &&
                vm.ActiveThread?.ThreadId == foreground.ThreadId && vm.ComposerText == draft &&
                peer.ReadComposerDraft(foreground.ThreadId) == draft &&
                peer.ReadSetting(AutoSettlePolicy.SettingKey) == global && peer.ReadComposerQueue().Count == 0 &&
                !peer.GetEvents(target.ThreadId).Any(evt => evt.EventType == "thread.auto_settled_locally"),
                "fresh title control has no cross-owner, provider, queue, or auto-settle side effects");
            Console.WriteLine("Native sidebar Rename preference accepted: physical stale and fresh title-only writes, exact independent opt-out/rank/branch/deadline and foreground preserved.");
        }
        finally
        {
            vm.StopLocalAutoSettle();
            vm.StopLocalScheduledTasks();
            vm.CloseOrchestration();
            if (window.IsVisible) window.Close();
        }

        ThreadRecord Root(string title, ThreadUiState state)
        {
            var owner = store.CreateThread(project, "Fixture", title, Selection);
            store.AppendTurn(owner.ThreadId, "Inert prompt.", "Inert answer.", Selection);
            store.WriteThreadUiStates([KeyValuePair.Create(owner.ThreadId, state)]);
            return store.GetThread(owner.ThreadId)!;
        }
        ThreadUiState State(string id) => peer.ReadThreadUiStates()[id];
        static bool Same(ThreadUiState? left, ThreadUiState? right) => left == right &&
            (left?.SnoozedUntil is not { } deadline || right?.SnoozedUntil is { } other && deadline.EqualsExact(other));
        string? Scalar(string sql, string id)
        {
            using var command = audit.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("$id", id);
            return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        string? History(string id) => Scalar("SELECT group_concat(sequence || ':' || event_type || ':' || occurred_at || ':' || payload_json, '\n') FROM (SELECT * FROM events WHERE thread_id=$id ORDER BY sequence);", id);
        string? Transcript(string id) => Scalar("SELECT json_extract(payload_json,'$.turns') || '|' || json_extract(payload_json,'$.lastActivityAt') FROM threads WHERE thread_id=$id;", id);
        int Writes(string id) => int.Parse(Scalar("SELECT COUNT(*) FROM fixture_rename_ui_writes WHERE thread_id=$id;", id)!,
            CultureInfo.InvariantCulture);
        Button? Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
            button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
        bool Hit(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2,
            control.Bounds.Height / 2), window) is { } point && window.InputHitTest(point) is Visual hit &&
            (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));

        void PhysicalRename(Button button, ThreadRecord owner, string title)
        {
            button.BringIntoView();
            WaitFor(() => button.DataContext is ThreadRow current && current.Thread.ThreadId == owner.ThreadId &&
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && Hit(button),
                "actual physical Rename target retained its exact mounted owner");
            var point = Center(button, window);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            ContextMenu? menu = null;
            WaitFor(() => (menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                .SingleOrDefault(item => item.IsOpen)) is not null, "real physical right-click opens native owner menu");
            var rename = menu!.Items.OfType<MenuItem>().Single(item => item.Header is string label && label is "重命名" or "Rename");
            Require(rename.IsEffectivelyEnabled, "actual owner context menu exposes enabled Rename");
            var activations = 0;
            rename.Click += (_, _) => activations++;
            Require(rename.Focus(), "actual popup Rename item receives native focus");
            Pump(60);
            var host = TopLevel.GetTopLevel(rename)!;
            host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            var input = ((Grid)button.Parent!).Children.OfType<TextBox>().Single();
            WaitFor(() => !menu.IsOpen && activations == 1 && input.IsEffectivelyVisible && input.IsKeyboardFocusWithin &&
                input.DataContext is ThreadRow inputOwner && inputOwner.Thread.ThreadId == owner.ThreadId &&
                input.Text == owner.Title && Math.Min(input.SelectionStart, input.SelectionEnd) == 0 &&
                Math.Max(input.SelectionStart, input.SelectionEnd) == owner.Title.Length,
                "real Space activates once and focused inline text editor owns complete original title");
            window.KeyTextInput(title);
            WaitFor(() => input.IsKeyboardFocusWithin && input.Text == title,
                "actual physical text input replaces full selected owner title");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            WaitFor(() => peer.GetThread(owner.ThreadId)?.Title == title &&
                Row(owner.ThreadId)?.DataContext is ThreadRow current && current.Thread.Title == title &&
                ((Grid)Row(owner.ThreadId)!.Parent!).Children.OfType<TextBox>().All(editor => !editor.IsEffectivelyVisible),
                "actual Enter commits title and dismisses the inline editor");
        }
    }
}
