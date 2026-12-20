using System.ComponentModel;
using System.Data.Common;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // This is presentation for one saved centered draft, not worktree or send authority.
    private sealed record CenteredDraftWorkspaceOwner(ProjectOption Project, WorktreeDraftOptions Options,
        long Visit, string? DraftId, ProjectComposerWorkspaceChoice? Saved, bool Conflict = false);

    private CenteredDraftWorkspaceOwner? _centeredDraftWorkspaceOwner;
    private bool _restoringCenteredDraftWorkspace;

    partial void OnComposerWorktreeOptionsChanged(WorktreeDraftOptions? oldValue, WorktreeDraftOptions? newValue)
    {
        if (oldValue is not null) oldValue.PropertyChanged -= CenteredDraftWorkspaceOptionChanged;
        if (newValue is not null) newValue.PropertyChanged += CenteredDraftWorkspaceOptionChanged;
    }

    private bool OwnsCenteredDraftWorkspace(ProjectOption project, WorktreeDraftOptions options, long visit) =>
        !IsOrchestrationClosing && visit == _composerDraftVisit && ActiveThread is null && IsNamedProjectDraft &&
        ReferenceEquals(DraftProject, project) && ReferenceEquals(ComposerWorktreeOptions, options) &&
        Projects.Contains(project) && !project.IsArchived && !project.IsRemote && options.OwnsDraftProject(project);

    private bool OwnsCenteredDraftWorkspace(CenteredDraftWorkspaceOwner owner) =>
        OwnsCenteredDraftWorkspace(owner.Project, owner.Options, owner.Visit);

    private void BindCenteredDraftWorkspace(bool restore)
    {
        _centeredDraftWorkspaceOwner = null;
        if (DraftProject is not { } project || ComposerWorktreeOptions is not { } options ||
            !OwnsCenteredDraftWorkspace(project, options, _composerDraftVisit) || PersistentEngine is not { } store)
            return;

        var owner = new CenteredDraftWorkspaceOwner(project, options, _composerDraftVisit, null, null);
        try
        {
            // The visible editor already owns this revision. Never replace it with a
            // newer revision read from another window merely to make this write pass.
            var revision = _projectComposerDraftRevisions.GetValueOrDefault(project.Id);
            var identity = store.ReadProjectComposerDraftIdentity(project.Id);
            if (identity is null || revision is null || ComposerText.Length == 0)
            {
                if (ComposerText.Length != 0 && (identity is not null || revision is not null))
                    RefuseCenteredDraftWorkspace(owner);
                else if (restore) ClearRetiredCenteredDraftWorkspace(options, identity?.DraftId);
                return;
            }

            owner = owner with { DraftId = identity.DraftId };
            if (!store.TryReadProjectComposerDraftWorkspaceChoice(project.Id, identity.DraftId, revision,
                    project.Location, out var saved) ||
                saved is not null && !IsPinnedCenteredDraftWorkspace(saved))
            {
                RefuseCenteredDraftWorkspace(owner);
                return;
            }
            _centeredDraftWorkspaceOwner = owner with { Saved = saved };
            if (!restore) return;

            ClearRetiredCenteredDraftWorkspace(options, saved is null ? null : identity.DraftId);
            if (saved is null) return;
            _restoringCenteredDraftWorkspace = true;
            try
            {
                options.SelectWorktree();
                options.RestoreBaseBranch(saved.BranchLabel, saved.CanonicalRef);
                options.PersistedCenteredDraftId = identity.DraftId;
            }
            finally { _restoringCenteredDraftWorkspace = false; }
        }
        catch (DbException) { RefuseCenteredDraftWorkspace(owner); }
    }

    private void ForgetCenteredDraftWorkspace(string projectId)
    {
        if (_centeredDraftWorkspaceOwner is not { } owner || owner.Project.Id != projectId ||
            !OwnsCenteredDraftWorkspace(owner)) return;
        _centeredDraftWorkspaceOwner = null;
        ClearRetiredCenteredDraftWorkspace(owner.Options, null);
    }

    private void ClearRetiredCenteredDraftWorkspace(WorktreeDraftOptions options, string? draftId)
    {
        if (options.PersistedCenteredDraftId is not { } applied || applied == draftId) return;
        _restoringCenteredDraftWorkspace = true;
        try
        {
            options.WorkspaceMode = options.WorkspaceModes[0];
            options.RestoreBaseBranch(null, null);
            options.PersistedCenteredDraftId = null;
        }
        finally { _restoringCenteredDraftWorkspace = false; }
    }

    private static bool IsPinnedCenteredDraftWorkspace(ProjectComposerWorkspaceChoice choice) =>
        choice is { WorktreeOverride: true, BranchLabel: { Length: > 0 } label,
                CanonicalRef: { Length: > 0 } fullRef } &&
        fullRef.Equals("refs/heads/" + label, StringComparison.Ordinal) &&
        NewThreadDraftPreferences.IsSafeBaseBranch(fullRef);

    private static ProjectComposerWorkspaceChoice? CaptureCenteredDraftWorkspace(ProjectOption project, WorktreeDraftOptions options)
    {
        // Only the user's checked local-ref picker and explicit Independent mode
        // are durable here. Editing the label manually revokes the saved picker ref.
        var next = new ProjectComposerWorkspaceChoice(project.Location, options.WorkspaceOverride,
            options.BaseBranch, options.SelectedBaseReference);
        return IsPinnedCenteredDraftWorkspace(next) ? next : null;
    }

    private void CenteredDraftWorkspaceOptionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_restoringCenteredDraftWorkspace || _creatingThread || IsOverlayOpen ||
            args.PropertyName is not (nameof(WorktreeDraftOptions.WorkspaceMode) or nameof(WorktreeDraftOptions.BaseBranch)) ||
            sender is not WorktreeDraftOptions options || DraftProject is not { } project ||
            !OwnsCenteredDraftWorkspace(project, options, _composerDraftVisit) ||
            PersistentEngine is not { } store || ComposerText.Length == 0 ||
            _projectComposerDraftRevisions.GetValueOrDefault(project.Id) is null)
            return;

        if (_centeredDraftWorkspaceOwner is not { } current || !OwnsCenteredDraftWorkspace(current))
            BindCenteredDraftWorkspace(restore: false);
        if (_centeredDraftWorkspaceOwner is not { Conflict: false, DraftId: { } draftId } owner ||
            !OwnsCenteredDraftWorkspace(owner)) return;

        var next = CaptureCenteredDraftWorkspace(project, options);
        if (next == owner.Saved) return;
        // Respect the ordinary text/attachment CAS before updating this row's
        // independent metadata. A rejected text flush leaves the stale revision.
        if (_pendingComposerTextDraft is { IsProject: true } pending && pending.Id == project.Id)
            FlushComposerTextDraft();
        if (!OwnsCenteredDraftWorkspace(owner) || !ReferenceEquals(_centeredDraftWorkspaceOwner, owner) ||
            _projectComposerDraftRevisions.GetValueOrDefault(project.Id) is not { } revision) return;
        try
        {
            if (store.TryUpdateProjectComposerDraftWorkspaceChoice(project.Id, draftId, revision, project.Location, next)
                is not { } nextRevision)
            {
                RefuseCenteredDraftWorkspace(owner);
                return;
            }
            RememberProjectComposerRevision(project.Id, nextRevision);
            _centeredDraftWorkspaceOwner = owner with { Saved = next };
            options.PersistedCenteredDraftId = next is null ? null : draftId;
        }
        catch (DbException) { RefuseCenteredDraftWorkspace(owner); }
    }

    private void RefuseCenteredDraftWorkspace(CenteredDraftWorkspaceOwner owner)
    {
        if (!OwnsCenteredDraftWorkspace(owner)) return;
        _centeredDraftWorkspaceOwner = owner with { Conflict = true };
        AttachmentFeedback = UiText.T("草稿的工作区选择已变化。未发送，请重新打开草稿确认。");
    }

    private bool HasCenteredDraftWorkspaceOwner(ProjectOption project) =>
        _centeredDraftWorkspaceOwner is { } owner && ReferenceEquals(owner.Project, project);

    private bool HasPersistedCenteredDraftWorkspace(ProjectOption project) =>
        _centeredDraftWorkspaceOwner is { Saved: not null } owner && ReferenceEquals(owner.Project, project);

    private bool CanDispatchCenteredDraftWorkspace(ProjectOption project)
    {
        if (!HasCenteredDraftWorkspaceOwner(project)) BindCenteredDraftWorkspace(restore: false);
        if (_centeredDraftWorkspaceOwner is not { } owner || !ReferenceEquals(owner.Project, project)) return true;
        if (!OwnsCenteredDraftWorkspace(owner)) return false;
        if (owner.Conflict) { RefuseCenteredDraftWorkspace(owner); return false; }
        try
        {
            if (owner.DraftId is { } draftId && PersistentEngine is { } store &&
                _projectComposerDraftRevisions.GetValueOrDefault(project.Id) is { } revision &&
                (owner.Saved is null || Directory.Exists(project.Location) &&
                    CaptureCenteredDraftWorkspace(project, owner.Options) == owner.Saved) &&
                store.TryReadProjectComposerDraftWorkspaceChoice(project.Id, draftId, revision, project.Location, out var saved) &&
                saved == owner.Saved) return true;
        }
        catch (DbException) { }
        RefuseCenteredDraftWorkspace(owner);
        return false;
    }
}
