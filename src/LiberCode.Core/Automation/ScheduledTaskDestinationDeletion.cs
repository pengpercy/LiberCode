namespace LiberCode.Core.Automation;

public sealed record DeletedScheduleWebhook(string TaskId, string DefinitionVersion);

public sealed partial class ScheduledTaskService
{
    public void RemoveLocalTasksBoundToDeletedDestination(string threadId, string projectId) =>
        _store?.RemoveBoundTasks(threadId, projectId);

    public IReadOnlyList<DeletedScheduleWebhook> ReadPendingDeletedScheduleWebhooks() =>
        _store?.ReadDeletedWebhooks() ?? [];

    public void CompleteDeletedScheduleWebhook(DeletedScheduleWebhook removed) =>
        _store?.CompleteDeletedWebhook(removed);
}
