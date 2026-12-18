using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarPendingQuestionSnooze()
    {
        // Frozen threadSnoozed.test.ts:200, 25f7fd47e22357cf.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "sidebar-snooze-owned-question";
        const string presetKey = "sidebar.snooze-presets.v1";
        const string draft = "Foreground draft must survive";
        var fixture = Directory.CreateTempSubdirectory("libercode-sidebar-snooze-question-");
        try
        {
            var db = Path.Combine(fixture.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting($"project.location:{project}", fixture.CreateSubdirectory("checkout").FullName);
            store.WriteSetting(presetKey, "0:77");
            var questionThread = store.CreateThread(project, "Fixture", "Owned question", Selection);
            var approvalThread = store.CreateThread(project, "Fixture", "Direct approval", Selection);
            var parent = store.CreateThread(project, "Fixture", "Delegated approval parent", Selection);
            var child = store.CreateThread(project, "Fixture", "PRIVATE_CHILD", Selection);
            var foreground = store.CreateThread(project, "Fixture", "Foreground", Selection);
            store.WriteComposerDraft(foreground.ThreadId, draft);
            var vm = new MainWindowViewModel(store) { ActiveThread = foreground, IsSidebarOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var sidebar = new WorkspaceSidebar { DataContext = vm };
            typeof(WorkspaceSidebar).GetProperty("SnoozeClock", hidden)!.SetValue(sidebar, new SidebarPresetClock());
            var window = new Window { Width = 410, Height = 860, Content = sidebar };
            var coordinator = Field<DelegationCoordinator>(vm, "_delegations");
            var tasks = Field<Dictionary<string, DelegatedTaskRecord>>(coordinator, "_tasks");
            var live = Field<Dictionary<string, CancellationTokenSource>>(vm, "_liveRuns");
            var pending = Field<Dictionary<string, PendingPreviewAction>>(vm, "_pendingActions");
            var questions = Field<Dictionary<string, ComposerProviderQuestion>>(vm, "_providerQuestions");
            using var questionRun = new CancellationTokenSource();
            using var approvalRun = new CancellationTokenSource();
            using var childRun = new CancellationTokenSource();
            const string taskId = "fixture-snooze-delegated-task";
            try
            {
                window.Show();
                Pump(220);
                var idleMenu = OpenSnooze(questionThread.ThreadId);
                Require(idleMenu.Items.OfType<MenuItem>().FirstOrDefault() is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "the real idle sidebar row has its saved preset before injecting requests");
                idleMenu.Close();
                Require(Deadline(questionThread.ThreadId) is null, "opening the idle menu never changes SQLite");
                Console.WriteLine("W1124 native preflight: the real idle sidebar row opened its saved snooze preset without a write.");

                // Seed only disposable fixture status in both SQLite and the exact mounted snapshot.
                // No provider or durable synthetic turn is needed for this paused request.
                SeedWaiting(questionThread);
                SeedWaiting(approvalThread);
                SeedWaiting(parent);
                SeedWaiting(child);
                var request = (ProviderUserQuestion)Activator.CreateInstance(typeof(ProviderUserQuestion), hidden, null,
                    ["fixture-snoozable-question", new ProviderUserQuestionItem[]
                        { new("input", "Synthetic heading", "Synthetic unanswered question", false,
                            [new("reply", "Synthetic option")]) }], null)!;
                live.Add(questionThread.ThreadId, questionRun);
                Require(Equals(typeof(MainWindowViewModel).GetMethod("ShowProviderQuestion", hidden)!.Invoke(vm,
                    [questionThread.ThreadId, questionRun, request]), true),
                    "the application accepts the exact synthetic owned local question");
                var receipt = questions[questionThread.ThreadId];

                var approval = AddApproval(approvalThread.ThreadId, approvalRun);
                var childApproval = AddApproval(child.ThreadId, childRun);
                tasks.Add(taskId, new DelegatedTaskRecord(taskId, parent.ThreadId, child.ThreadId, "PRIVATE_CHILD_TASK",
                    Selection, DelegationIsolation.Shared, null, DelegatedTaskState.Waiting, null,
                    DateTimeOffset.UtcNow, null, PendingApprovalId: childApproval.Id));

                typeof(MainWindowViewModel).GetMethod("UpdateThreadRows", hidden)!.Invoke(vm, [false]);
                WaitFor(() => PendingRow(questionThread.ThreadId) && PendingRow(approvalThread.ThreadId) && PendingRow(parent.ThreadId),
                    "all three actual mounted rows project the synthetic owned requests");
                Require(request.IsPending && ReferenceEquals(typeof(ComposerProviderQuestion)
                    .GetProperty("Request", hidden)!.GetValue(receipt), request) &&
                    vm.ActiveThread?.ThreadId == foreground.ThreadId,
                    "the projected question is genuinely unanswered and belongs to a background local row");
                Require(!SnoozeTarget(approvalThread.ThreadId).IsEffectivelyVisible &&
                    !SnoozeTarget(parent.ThreadId).IsEffectivelyVisible &&
                    Deadline(approvalThread.ThreadId) is null && Deadline(parent.ThreadId) is null,
                    "the actual sidebar offers no snooze to either direct or delegated approval");
                var questionAction = SnoozeTarget(questionThread.ThreadId);
                if (!questionAction.IsEffectivelyVisible)
                    Console.WriteLine("W1124 native old outcome: the mounted owned question hid snooze like both approval rows.");
                Require(questionAction is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "W1124 red: an owned unanswered local question must expose the real sidebar snooze action.");

                var menu = OpenSnooze(questionThread.ThreadId);
                var preset = menu.Items.OfType<MenuItem>().First();
                Require(preset.IsEffectivelyEnabled, "the saved preset is a usable real menu item for the pending question");
                var popup = TopLevel.GetTopLevel(preset)!;
                var at = preset.TranslatePoint(new Point(preset.Bounds.Width / 2, preset.Bounds.Height / 2), popup)!.Value;
                popup.MouseMove(at);
                popup.MouseDown(at, MouseButton.Left);
                popup.MouseUp(at, MouseButton.Left);
                var exact = new DateTimeOffset(2032, 4, 7, 21, 17, 0, TimeSpan.Zero);
                WaitFor(() => Deadline(questionThread.ThreadId) == exact,
                    "the actual preset click commits the exact deadline through a separate SQLite read connection");
                vm.Snooze(vm.RecentThreads.Single(row => row.Thread.ThreadId == approvalThread.ThreadId).Thread, exact);
                vm.Snooze(vm.RecentThreads.Single(row => row.Thread.ThreadId == parent.ThreadId).Thread, exact);
                Require(Deadline(approvalThread.ThreadId) is null && Deadline(parent.ThreadId) is null &&
                    vm.ActiveThread?.ThreadId == foreground.ThreadId && request.IsPending &&
                    ReferenceEquals(questions.GetValueOrDefault(questionThread.ThreadId), receipt) &&
                    ReferenceEquals(live.GetValueOrDefault(questionThread.ThreadId), questionRun) && !questionRun.IsCancellationRequested &&
                    !pending[approvalThread.ThreadId].DecisionSubmitted && !pending[child.ThreadId].DecisionSubmitted &&
                    peer.ListThreads().All(thread => thread.Turns.Count == 0) && peer.ReadComposerQueue().Count == 0 &&
                    peer.ReadComposerDraft(foreground.ThreadId) == draft && peer.ReadSetting(presetKey) == "0:77",
                    "the snooze holds the exact unanswered instance, writes no approval deadlines, and sends or navigates nowhere");
                Console.WriteLine("W1124 native pending-question snooze: saved preset persisted, request retained, direct and delegated approvals refused.");

                void SeedWaiting(ThreadRecord thread)
                {
                    using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db }.ToString());
                    raw.Open();
                    using var inject = raw.CreateCommand();
                    inject.CommandText = "UPDATE threads SET payload_json = $payload WHERE thread_id = $thread;";
                    inject.Parameters.AddWithValue("$thread", thread.ThreadId);
                    inject.Parameters.AddWithValue("$payload",
                        JsonSerializer.Serialize(thread with { Status = ThreadStatus.Waiting }, LiberCodeJsonContext.Default.ThreadRecord));
                    Require(inject.ExecuteNonQuery() == 1 && peer.GetThread(thread.ThreadId) is
                        { Status: ThreadStatus.Waiting, Turns.Count: 0 }, "only the identified disposable row becomes waiting");
                    var index = vm.Threads.ToList().FindIndex(row => row.ThreadId == thread.ThreadId);
                    vm.Threads[index] = peer.GetThread(thread.ThreadId)!;
                }

                ProviderApproval AddApproval(string id, CancellationTokenSource run)
                {
                    live.Add(id, run);
                    var value = (ProviderApproval)Activator.CreateInstance(typeof(ProviderApproval), hidden, null,
                        ["PRIVATE_TOOL", "PRIVATE_ACTION", run.Token, TimeSpan.FromMinutes(1)], null)!;
                    var action = new PendingPreviewAction(true);
                    typeof(PendingPreviewAction).GetProperty("Approval", hidden)!.SetValue(action, value);
                    pending.Add(id, action);
                    return value;
                }

                DateTimeOffset? Deadline(string id) => peer.ReadThreadUiStates().GetValueOrDefault(id)?.SnoozedUntil;
                Button? Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
                bool PendingRow(string id) => Row(id)?.DataContext is ThreadRow { HasPendingTitleInput: true };
                Button SnoozeTarget(string id)
                {
                    WaitFor(() => Row(id) is not null, "the native stable row is mounted");
                    var row = Row(id)!;
                    window.MouseMove(Center(row, window));
                    Pump(110);
                    return row.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Classes.Contains("rowActions"))
                        .Children.OfType<Button>().First();
                }
                ContextMenu OpenSnooze(string id)
                {
                    var action = SnoozeTarget(id);
                    var hit = window.InputHitTest(Center(action, window)) as Visual;
                    Require(action.IsEffectivelyVisible && hit is not null && (hit == action || action.IsVisualAncestorOf(hit)),
                        "the mounted snooze button owns the actual pointer hit");
                    Click(window, action);
                    return window.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>().Single(menu => menu.IsOpen);
                }
            }
            finally
            {
                questions.Remove(questionThread.ThreadId);
                pending.Remove(approvalThread.ThreadId);
                pending.Remove(child.ThreadId);
                tasks.Remove(taskId);
                live.Remove(questionThread.ThreadId);
                live.Remove(approvalThread.ThreadId);
                live.Remove(child.ThreadId);
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { fixture.Delete(recursive: true); }

        static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, hidden)!.GetValue(owner)!;
    }
}
