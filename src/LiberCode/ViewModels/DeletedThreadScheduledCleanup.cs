using System.Data.Common;
using LiberCode.Core.Automation;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void ReconcileDeletedThreadSchedules(SqliteOrchestrationEngine engine, ScheduledTaskService store)
    {
        try
        {
            foreach (var owner in engine.ReadPendingThreadScheduleDeletes())
            {
                if (_hostLifetime.IsCancellationRequested) return;
                // Read the current destination under the schedules store's
                // writer transaction; never carry forward old task IDs.
                if (engine.HasScheduledDestination(owner.ThreadId, owner.ProjectId)) continue;
                store.RemoveLocalTasksBoundToDeletedDestination(owner.ThreadId, owner.ProjectId);
                engine.CompleteThreadScheduleDelete(owner.ThreadId, owner.ProjectId, owner.IntentId);
            }

            foreach (var removed in store.ReadPendingDeletedScheduleWebhooks())
            {
                if (_hostLifetime.IsCancellationRequested) return;
                if (File.Exists(WebhookMetadataPath(engine.DatabasePath)))
                {
                    var (endpoints, secrets) = OpenScheduledWebhooks(engine.DatabasePath);
                    foreach (var endpointId in endpoints.RetireDeletedDefinition(removed))
                        DeleteWebhookSecret(secrets, endpointId);
                }
                store.CompleteDeletedScheduleWebhook(removed);
            }
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException)
        {
            // Whichever journal entry was not committed remains for a later
            // settings reload or worker pass. No missing target is run meanwhile.
            AppDiagnostics.Event("scheduled.thread_cleanup_deferred", error);
        }
    }
}
