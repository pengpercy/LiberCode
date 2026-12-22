using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

internal sealed record SidebarGroupDraftStart(ProjectOption Project, string Location, Guid GroupId, string GroupName,
    long Visit, SqliteOrchestrationEngine Store, SidebarGroupDraft? Initial);

public sealed partial class MainWindowViewModel
{
    internal SidebarGroupDraftStart? CaptureSidebarGroupDraftStart(SidebarActiveGroupSection section, SidebarActiveGroupMenu menu)
    {
        if (PersistentEngine is not { } store || section.FoldKey is not { } key || section.Name is not { } name ||
            menu.CurrentGroup != key.GroupId || menu.Row.Project is not { } project ||
            project.Id != key.ProjectId || project.Id == ScratchProjectId ||
            menu.Visit != ComposerDraftVisit || !CanGroupSidebarActiveRow(menu.Row)) return null;
        try
        {
            if (!IsRegisteredStartProject(store, project) || !Directory.Exists(project.Location) ||
                !store.TryReadActiveSidebarGroupDraft(project.Id, key.GroupId, project.Location, out var saved)) return null;
            return new(project, project.Location, key.GroupId, name, menu.Visit, store, saved);
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { return null; }

    }

    private bool IsSidebarGroupDraftStartOwned(SidebarGroupDraftStart start) =>
        !IsOrchestrationClosing && !IsScheduledWorker && !IsStaticPreview && !_hostLifetime.IsCancellationRequested &&
        ReferenceEquals(start.Store, PersistentEngine) && start.Visit == ComposerDraftVisit &&
        start.Project.Location == start.Location && Directory.Exists(start.Location) &&
        IsRegisteredStartProject(start.Store, start.Project);

    internal bool SaveSidebarGroupDraft(SidebarGroupDraftStart start, string body, Guid? revision, out SidebarGroupDraft? saved)
    {
        saved = null;
        try
        {
            return IsSidebarGroupDraftStartOwned(start) &&
                start.Store.TryWriteSidebarGroupDraft(start.Project.Id, start.GroupId, start.Location, body, revision, out saved);
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { return false; }
    }

    internal ModelSelection? SidebarGroupDraftModel(SidebarGroupDraftStart start)
    {
        var selection = CurrentSelection();
        return selection is { Driver: ProviderDriverKind.Codex } &&
            Providers.FirstOrDefault(provider => provider.InstanceId == selection.InstanceId && provider.Driver == selection.Driver)
                is { } registered && string.IsNullOrEmpty(registered.Configuration?.RemoteHost) &&
            !IsProjectProviderDisabled(start.Project.Id, selection.InstanceId) ? selection : null;
    }

    internal Task<bool> SendSidebarGroupDraftAsync(SidebarGroupDraftStart start, SidebarGroupDraft saved, ModelSelection selection,
        Func<bool> ownsDialog)
    {
        if (!IsPlainSidebarGroupDraft(saved.Body) || _creatingThread || IsRecordingVoice || ComposerImportInProgress() ||
            IsSavingCurrentComposerQueue) return Task.FromResult(false);
        return SelectWorkspaceDestinationAfterDraftAsync(() => false, () =>
        {
            ThreadRecord? created;
            var prompt = new QueuedPrompt(Guid.NewGuid(), selection,
                new ComposerSubmission(saved.Body, [], selection.InstanceId, [],
                    RuntimeCeiling: RuntimeMode.ApprovalRequired, InteractionCeiling: InteractionMode.Default)
                { RequiredLocalCheckout = start.Location });
            try
            {
                if (!ownsDialog() || !IsSidebarGroupDraftStartOwned(start) || SidebarGroupDraftModel(start) != selection ||
                    _creatingThread || IsRecordingVoice || ComposerImportInProgress() || IsSavingCurrentComposerQueue)
                    return false;

                created = start.Store.TryCreateThreadAndQueueSidebarGroupDraft(ToStoredPrompt("", prompt),
                    start.Project.Id, start.GroupId, start.Location, start.Project.Name, TitleFromPrompt(saved.Body),
                    saved.Body, saved.Revision, RuntimeMode.ApprovalRequired, InteractionMode.Default);
                if (created is null) return false;
            }
            catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { return false; }

            _queues.Add(created.ThreadId, [MarkPersisted(prompt)]);
            Threads.Insert(0, created);
            _sidebarActiveGroupsLoaded = false;
            PersistThreadOrder();
            SelectThread(created);
            UpdateThreadRows();
            NotifyQueue();
            TryRunNextQueuedPrompt(created.ThreadId);
            return true;
        });
    }

    internal bool HasRecoverableSidebarGroupDrafts(ProjectOption project)
    {
        try
        {
            return PersistentEngine is { } store && IsRegisteredStartProject(store, project) &&
                store.HasSavedSidebarGroupDraft(project.Id, project.Location);
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { return false; }
    }

    internal IReadOnlyList<SidebarGroupDraft> ReadRecoverableSidebarGroupDrafts(ProjectOption project)
    {
        try
        {
            return PersistentEngine is { } store && !IsOrchestrationClosing && IsRegisteredStartProject(store, project)
                ? store.ReadSavedSidebarGroupDrafts(project.Id, project.Location) : [];
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { return []; }
    }

    internal static bool IsPlainSidebarGroupDraft(string body) =>
        !string.IsNullOrWhiteSpace(body) && !StoredComposerPrompt.RequiresCommandReview(body.TrimStart()) &&
        !ComposerTriggerDetection.TryParseSideChat(body, out _);
}
