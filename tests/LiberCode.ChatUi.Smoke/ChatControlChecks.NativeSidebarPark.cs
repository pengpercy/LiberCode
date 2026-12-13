using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen Sidebar.logic.test.ts:418. All projects, edits and UI states are disposable.
    internal static void NativeSidebarPark()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-sidebar-park-");
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.CreateSubdirectory("empty").FullName);
            foreach (var scenario in new[] { "settle", "background", "snooze", "denied", "save", "inactive", "child", "undo",
                "remark", "other-mark", "edit" })
                Run(scenario);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            fixture.Delete(recursive: true);
        }

        void Run(string scenario)
        {
            var db = Path.Combine(fixture.FullName, scenario + ".sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            var root = fixture.CreateSubdirectory(scenario).FullName;
            store.WriteSetting("project.location:park", root);
            var before = store.CreateThread("park", "Local", "Prior", Selection);
            var source = store.CreateThread("park", "Local", "Park me", Selection);
            var foreign = store.CreateThread("other", "Elsewhere", "Different project", Selection);
            var asleep = store.CreateThread("park", "Local", "Snoozed", Selection);
            var target = store.CreateThread("park", "Local", "Next eligible", Selection);
            // The sidebar offers explicit Mark unread on a completed conversation only.
            var marked = scenario switch { "remark" => target, "other-mark" => before, _ => null };
            if (marked is not null)
                store.AppendTurn(marked.ThreadId, "Offline fixture", "Done", Selection);
            var order = new[] { before, source, foreign, asleep, target };
            store.WriteThreadUiStates(order.Select((t, i) => KeyValuePair.Create(t.ThreadId, new ThreadUiState(
                false, false, false, t == asleep ? DateTimeOffset.UtcNow.AddDays(1) : null, true, i, null, null))));
            store.WriteComposerDraft(source.ThreadId, "unsubmitted source");
            store.WriteComposerDraft(target.ThreadId, "unsubmitted target");
            var held = scenario is "save" or "inactive" or "child" or "undo" or "remark" or "other-mark" or "edit";
            // Lay out the inspector at its final width before trying to click the file editor action.
            var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, IsRightPanelOpen = held };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.SelectThreadCommand.Execute(scenario == "background" ? before : source);
            vm.MarkUnread(target);
            var window = new MainWindow { Width = 1220, Height = 820, DataContext = vm };
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writes = 0;
            try
            {
                window.Show();
                window.Activate();
                Pump(240);
                Require(window.IsActive && vm.RecentThreads.Select(r => r.Thread.ThreadId)
                    .SequenceEqual(order.Select(t => t.ThreadId)) && vm.IsSnoozed(asleep),
                    "the source is between two siblings, with another project and a snoozed row ahead of the destination");
                if (scenario == "denied")
                {
                    using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
                    connection.Open();
                    using var deny = connection.CreateCommand();
                    deny.CommandText = "CREATE TRIGGER deny_park BEFORE UPDATE OF is_settled ON thread_ui_state " +
                        "WHEN NEW.is_settled = 1 BEGIN SELECT RAISE(ABORT, 'denied'); END;";
                    deny.ExecuteNonQuery();
                }
                var sourceDraft = "unsubmitted source";
                var file = Path.Combine(root, "draft.txt");
                TextBox? editor = null;
                if (held)
                {
                    File.WriteAllText(file, "original");
                    var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                    vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("draft.txt", file, null, "", ""));
                    var edit = inspector.FindControl<Button>("EditInspectorText")!;
                    Await(() => vm.ActiveInspectorFile?.FullPath == file && vm.CanStartInspectorTextEdit &&
                        vm.InspectorFileText.Contains("original", StringComparison.Ordinal) &&
                        edit.IsEffectivelyVisible && edit.IsEffectivelyEnabled && edit.Bounds.Width > 0 && edit.Bounds.Height > 0 &&
                        window.InputHitTest(Center(edit, window)) is Visual editHit && (editHit == edit || edit.IsVisualAncestorOf(editHit)),
                        "the exact local file is loaded and Edit owns the pointer hit: " + scenario);
                    Click(window, edit);
                    editor = inspector.FindControl<TextBox>("InspectorTextEditor")!;
                    Await(() => vm.IsInspectorTextEditing && editor is { IsEffectivelyVisible: true, Text: "original" },
                        "native file editor is ready: " + scenario);
                    Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = Save;
                    typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(vm, writer);
                }

                var row = window.FindControl<WorkspaceSidebar>("Sidebar")!.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.IsEffectivelyVisible && b.Classes.Contains("threadRow") &&
                        b.DataContext is ThreadRow r && r.Thread.ThreadId == source.ThreadId);
                window.MouseMove(Center(row, window));
                Pump(110);
                var actions = row.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Classes.Contains("rowActions"));
                var button = actions.Children.OfType<Button>().ElementAt(scenario == "snooze" ? 0 : 1);
                var hit = window.InputHitTest(Center(button, window)) as Visual;
                Require(button.IsEffectivelyVisible && hit is not null && (hit == button || button.IsVisualAncestorOf(hit)),
                    "the real hover action owns the pointer hit");
                if (editor is not null) editor.Text = "saved before navigation";
                Click(window, button);
                if (scenario == "snooze")
                {
                    var menu = window.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>().Single(m => m.IsOpen);
                    var item = menu.Items.OfType<MenuItem>().First();
                    var popup = TopLevel.GetTopLevel(item)!;
                    var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
                    popup.MouseMove(point);
                    popup.MouseDown(point, MouseButton.Left);
                    popup.MouseUp(point, MouseButton.Left);
                    Pump(150);
                }
                var persisted = store.ReadThreadUiStates()[source.ThreadId];
                Require(scenario == "snooze" ? persisted.SnoozedUntil > DateTimeOffset.UtcNow :
                    persisted.IsSettled == (scenario != "denied"), "the exact native park result reached SQLite: " + scenario);
                if (held)
                {
                    Await(() => writes == 1, "the inspector save was started");
                    Require(vm.ActiveThread?.ThreadId == source.ThreadId && Unread() && File.ReadAllText(file) == "original",
                        "the active thread and the next unread marker must wait for the actual save");
                    if (marked is not null)
                    {
                        var rowToMark = vm.RecentThreads.Single(r => r.Thread.ThreadId == marked.ThreadId);
                        Require(rowToMark.Thread.Status == ThreadStatus.Completed && !rowToMark.IsRunning &&
                            rowToMark.IsUnread == (scenario == "remark"), "the exact sidebar menu action is available");
                        // Exercise the public menu callback, including re-marking an already unread target.
                        vm.MarkUnread(rowToMark.Thread);
                    }
                    if (scenario == "edit")
                    {
                        var input = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                        Require(input.IsEffectivelyVisible && input.Text == sourceDraft && input.Focus(),
                            "the original composer is still editable while the inspector write is held");
                        input.SelectAll();
                        sourceDraft = "still editing here";
                        window.KeyTextInput(sourceDraft);
                        Pump(80);
                        Require(input.IsFocused && input.Text == sourceDraft && vm.ComposerText == sourceDraft &&
                            vm.ActiveThread?.ThreadId == source.ThreadId && vm.IsSavingInspectorText && Unread(),
                            $"the held save must not take the edit: focus={input.IsFocused}, input={input.Text}, vm={vm.ComposerText}");
                        // Render pumping alone need not advance the real 400 ms draft debounce.
                        RunTimerLoop();
                        Require(input.IsFocused && input.Text == sourceDraft && vm.ComposerText == sourceDraft &&
                            vm.ActiveThread?.ThreadId == source.ThreadId && vm.IsSavingInspectorText && Unread() &&
                            store.ReadComposerDraft(source.ThreadId) == sourceDraft &&
                            store.ReadComposerDraft(target.ThreadId) == "unsubmitted target",
                            $"the explicit edit belongs only to the source draft: focus={input.IsFocused}, " +
                            $"input={input.Text}, vm={vm.ComposerText}, saved={store.ReadComposerDraft(source.ThreadId)}");
                    }
                    if (scenario == "inactive")
                        typeof(MainWindowViewModel).GetMethod("SetConversationWindowActive", hidden)!.Invoke(vm, [false]);
                    if (scenario == "child")
                    {
                        var child = new DelegatedTaskRecord("fixture-child", target.ThreadId, null, "inert", Selection,
                            DelegationIsolation.Shared, null, DelegatedTaskState.Running, null, DateTimeOffset.UtcNow, null);
                        typeof(SqliteOrchestrationEngine).GetMethod("WriteDelegatedTask", hidden)!.Invoke(store, [child, false]);
                    }
                    if (scenario == "undo")
                        store.WriteThreadUiStates([new(source.ThreadId, persisted with { IsSettled = false, SettledAt = null })]);
                    release.TrySetResult();
                    Await(() => !vm.IsSavingInspectorText && File.ReadAllText(file) == "saved before navigation",
                        "the real save landed exactly once");
                    Pump(160);
                    Require(writes == 1, "only one native save");
                }
                var advance = scenario is "settle" or "snooze" or "save" or "other-mark";
                var expected = advance ? target : scenario == "background" ? before : source;
                Require(vm.ActiveThread?.ThreadId == expected.ThreadId && Unread() == !advance,
                    $"W877 EXPECTED NATIVE SIDEBAR PARK RED: {scenario}, owner={vm.ActiveThread?.Title}, unread={Unread()}");
                Require((!advance || vm.ComposerText == "unsubmitted target") &&
                    (scenario != "edit" || vm.ComposerText == sourceDraft) &&
                    (marked is null || vm.RecentThreads.Single(r => r.Thread.ThreadId == marked.ThreadId).IsUnread) &&
                    store.ReadComposerDraft(source.ThreadId) == sourceDraft &&
                    store.ReadComposerDraft(target.ThreadId) == "unsubmitted target" &&
                    store.ListThreads().All(t => t.Turns.Count == (t.ThreadId == marked?.ThreadId ? 1 : 0)),
                    "manual unread survives, with no send or transfer of either draft");

                bool Unread() => vm.RecentThreads.Single(r => r.Thread.ThreadId == target.ThreadId).IsUnread;
                async Task<WorkspaceTextSaveOutcome> Save(WorkspaceTextSnapshot snapshot, string content, CancellationToken token)
                {
                    writes++;
                    await release.Task.WaitAsync(token);
                    return await WorkspaceTextEdit.SaveAsync(snapshot, content, token);
                }
            }
            finally
            {
                release.TrySetResult();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }

        static void Await(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 120 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }
}
