using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Automation;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen T3 runtimeLayer.test.ts:528. All engine data and endpoints are
    // disposable local fixtures; no schedules or listener are started.
    internal static void ScheduleConversationDeletion()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var temp = Directory.CreateTempSubdirectory("libercode-thread-scheduled-lifecycle-");
        try
        {
            var file = Path.Combine(temp.FullName, "workspace.db");
            using var workspaceStore = new SqliteOrchestrationEngine(file);
            var projectPath = temp.CreateSubdirectory("one").FullName;
            var otherPath = temp.CreateSubdirectory("two").FullName;
            workspaceStore.WriteSetting("project.location:one", projectPath);
            workspaceStore.WriteSetting("project.location:two", otherPath);
            workspaceStore.WriteSetting("scheduledTasks.timeZone", TimeZoneInfo.Utc.Id);
            var held = workspaceStore.CreateThread("one", "Fixture One", "Disposable target only", Selection);
            var peer = workspaceStore.CreateThread("two", "Fixture Two", "Other disposable target", Selection);
            var schedules = ScheduledTaskService.OpenLocal(file + ".schedules.db", TimeZoneInfo.Utc);
            var webhookPath = file + ".scheduled-webhooks.db";
            var webhooks = new ScheduledWebhookStore(webhookPath);
            var bound = Save("bound", held);
            var hooked = Save("hooked", held);
            var independent = Save("independent", null);
            var detached = Save("detached", held);
            detached = schedules.Upsert(detached with { DestinationThreadId = null });
            var moved = Save("moved", held);
            moved = schedules.Upsert(moved with { ProjectId = peer.ProjectId, DestinationThreadId = peer.ThreadId });
            var other = Save("other", peer);
            var now = DateTimeOffset.UtcNow;
            var prior = schedules.CaptureLocalDefinitionEdit(other.TaskId)!;
            Require(schedules.TryStartLocalRun(prior, peer.ThreadId, now) &&
                schedules.FinishLocalRun(other.TaskId, peer.ThreadId, now, "completed"),
                "the unrelated conversation's synthetic last run is written without a provider");
            var otherHistory = schedules.List().Single(entry => entry.TaskId == other.TaskId);
            var endpoint = new ScheduledWebhookEndpoint("inert-deleted-hook", hooked.TaskId,
                schedules.CaptureLocalDefinitionEdit(hooked.TaskId)!.DefinitionVersion);
            var survivorEndpoint = new ScheduledWebhookEndpoint("inert-survivor-hook", other.TaskId,
                schedules.CaptureLocalDefinitionEdit(other.TaskId)!.DefinitionVersion);
            foreach (var item in new[] { endpoint, survivorEndpoint })
            {
                Require(webhooks.Create(item) && webhooks.TryAccept(item.EndpointId, "synthetic-local-receipt", now),
                    "a local webhook receipt was seeded without opening an ingress listener");
                Require(webhooks.Finish(item.EndpointId, "synthetic-local-receipt", "completed"),
                    "the inert webhook row is in a stable completed state");
            }

            var vm = new MainWindowViewModel(workspaceStore) { ActiveThread = held };
            var main = new MainWindow { Width = 1040, Height = 680, DataContext = vm };
            main.Show();
            SettingsWindow? settings = null;
            try
            {
                Pump(230);
                var sidebar = main.FindControl<WorkspaceSidebar>("Sidebar")!;
                var invoker = sidebar.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
                var archive = typeof(WorkspaceSidebar).GetMethod("ConfirmArchive", hidden)!;
                archive.Invoke(sidebar, [new[] { held }]);
                Await(() => main.OwnedWindows.Any(window => window.IsVisible), "archive opens the actual confirmation dialog");
                var dialog = main.OwnedWindows.Single(window => window.IsVisible);
                Require(!workspaceStore.ReadThreadUiStates().Any(pair => pair.Key == held.ThreadId && pair.Value.IsArchived),
                    "opening the archive confirmation does not alter the conversation");
                Click(dialog, dialog.GetVisualDescendants().OfType<Button>().Single(button => button.IsDefault));
                Await(() => workspaceStore.ReadThreadUiStates().Any(pair => pair.Key == held.ThreadId && pair.Value.IsArchived),
                    "confirmed archive marks the disposable thread archived");

                var page = vm.Settings.ScheduledTasks!;
                vm.Settings.OpenPage("Scheduled Tasks");
                settings = new SettingsWindow { Width = 900, Height = 680, DataContext = vm.Settings };
                settings.Show();
                RefreshRows();
                var staleRun = page.Rows.Single(row => row.Overview.Task.TaskId == bound.TaskId);
                Require(schedules.List().Any(task => task.TaskId == hooked.TaskId) &&
                    webhooks.Find(endpoint.EndpointId) is not null && webhooks.ListDeliveries(endpoint.EndpointId).Count == 1,
                    "confirmed archive preserves both bound definitions and the hook receipt");
                settings.Close();
                settings = null;
                main.Activate();
                Pump(100);

                var delete = typeof(WorkspaceSidebar).GetMethod("ConfirmDeletion", hidden)!;
                var overlay = main.FindControl<Grid>("DeleteConversationOverlay")!;
                delete.Invoke(sidebar, [vm, invoker, new[] { held }]);
                Await(() => overlay.IsEffectivelyVisible, "permanent removal opens the real confirmation overlay");
                Click(main, main.FindControl<Button>("CancelConversationDeletionButton")!);
                Require(workspaceStore.GetThread(held.ThreadId) is not null &&
                    schedules.List().Any(task => task.TaskId == bound.TaskId),
                    "canceling permanent removal leaves the conversation and task untouched");
                // Fail only the second database's cleanup, after the
                // schedules transaction has durably removed both definitions.
                ExecuteWebhookSql("""
                    CREATE TRIGGER fail_fixture_delivery_delete BEFORE DELETE ON scheduled_webhook_deliveries
                    WHEN OLD.endpoint_id = 'inert-deleted-hook'
                    BEGIN SELECT RAISE(ABORT, 'inert fixture failed webhook cleanup'); END;
                    """);
                delete.Invoke(sidebar, [vm, invoker, new[] { held }]);
                Await(() => overlay.IsEffectivelyVisible, "a separate explicit delete reopens confirmation");
                Click(main, overlay.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Classes.Contains("destructive")));
                Await(() => workspaceStore.GetThread(held.ThreadId) is null, "only the confirmed disposable conversation disappears");

                vm.Settings.OpenPage("Scheduled Tasks");
                settings = new SettingsWindow { Width = 900, Height = 680, DataContext = vm.Settings };
                settings.Show();
                RefreshRows();
                var survivors = new[] { independent.TaskId, detached.TaskId, moved.TaskId, other.TaskId };
                Require(page.Rows.Select(row => row.Overview.Task.TaskId).ToHashSet().SetEquals(survivors) &&
                    schedules.List().Select(task => task.TaskId).ToHashSet().SetEquals(survivors),
                    "Permanently deleting the conversation removes only its currently bound schedules from the real settings list and store.");
                Require(schedules.List().Single(task => task.TaskId == detached.TaskId).DestinationThreadId is null &&
                    schedules.List().Single(task => task.TaskId == moved.TaskId).DestinationThreadId == peer.ThreadId &&
                    schedules.List().Single(task => task.TaskId == other.TaskId) == otherHistory,
                    "detached and rebound definitions and unrelated last-run history are retained");
                Require(webhooks.Find(endpoint.EndpointId) is not null && webhooks.ListDeliveries(endpoint.EndpointId).Count == 1,
                    "failure in the second database rolled back the endpoint change but did not revive its removed schedule");

                // A captured old button target still reaches the actual guarded
                // entry point, which must reject it before provider admission.
                using var foreground = ScheduledWorkerLease.TryAcquire(file, ScheduledWorkerRole.Foreground)
                    ?? throw new InvalidOperationException("the inert fixture could not acquire its foreground admission lease");
                var lease = typeof(MainWindowViewModel).GetField("_scheduleForegroundLease", hidden)!;
                lease.SetValue(vm, foreground);
                try
                {
                    var run = typeof(MainWindowViewModel).GetMethod("RunLocalScheduledTaskAsync", hidden)!;
                    var result = (Task<string?>)run.Invoke(vm, [bound.TaskId, null, staleRun.Overview.Task, null, null, null])!;
                    Await(() => result.IsCompleted, "the stale run action completes locally");
                    var refusal = result.GetAwaiter().GetResult();
                    Require(refusal is "任务已删除或不可用。",
                        $"a stale Run Now action is rejected because the task was removed (observed: {refusal})");
                }
                finally { lease.SetValue(vm, null); }

                void RefreshRows()
                {
                    var refresh = page.ReloadCommand.ExecuteAsync(null);
                    Await(() => refresh.IsCompletedSuccessfully && !page.Loading,
                        "the real settings page reload completed");
                }
            }
            finally
            {
                settings?.Close();
                foreach (var child in main.OwnedWindows.ToArray()) child.Close();
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }

            workspaceStore.Dispose();
            ExecuteWebhookSql("DROP TRIGGER fail_fixture_delivery_delete;");
            // A new workspace store and VM must recover cleanup without
            // relying on a deferred task ID held by the previous window.
            using (var reopened = new SqliteOrchestrationEngine(file))
            {
                var next = new MainWindowViewModel(reopened) { ActiveThread = reopened.GetThread(peer.ThreadId) };
                try
                {
                    var page = next.Settings.ScheduledTasks!;
                    var refresh = page.ReloadCommand.ExecuteAsync(null);
                    Await(() => refresh.IsCompletedSuccessfully && !page.Loading,
                        "a fresh workspace reload retries the failed local cleanup");
                    Require(webhooks.Find(endpoint.EndpointId) is null &&
                        webhooks.ListDeliveries(endpoint.EndpointId).Count == 0 &&
                        !webhooks.TryAccept(endpoint.EndpointId, "late-inert-receipt", now.AddMinutes(1)) &&
                        webhooks.Find(survivorEndpoint.EndpointId) is not null &&
                        webhooks.ListDeliveries(survivorEndpoint.EndpointId).Count == 1 &&
                        schedules.List().Single(task => task.TaskId == other.TaskId) == otherHistory,
                        "after reopening a failed hook cleanup retires only its exact definition and preserves unrelated history");
                }
                finally { typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(next, []); }
            }

            void ExecuteWebhookSql(string sql)
            {
                using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = webhookPath, Pooling = false }.ToString());
                db.Open();
                using var command = db.CreateCommand();
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }

            ScheduledTaskRecord Save(string id, ThreadRecord? target) => schedules.Upsert(new(
                id, id, "Synthetic local schedule only", ScheduleTriggerKind.Interval, Enabled: false,
                IntervalMs: 3_600_000, ProjectId: target?.ProjectId ?? "one", ProviderId: "unregistered-inert-provider",
                ModelId: "never-launch", ProviderDriver: "Codex", DestinationThreadId: target?.ThreadId,
                WorkspaceMode: "project"));
        }
        finally { temp.Delete(recursive: true); }

        static void Await(Func<bool> ready, string description)
        {
            for (var elapsed = 0; !ready() && elapsed < 8000; elapsed += 20) Pump(20);
            Require(ready(), description);
        }
    }
}
