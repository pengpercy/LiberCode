using System.ComponentModel;
using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private DispatcherTimer? _newThreadDraftTimer;
    private (string ProjectId, string Body, string? PreviousRevision, NewThreadDraftPreferences? Preferences)? _pendingNewThreadDraft;
    private string? _shownNewThreadDraftRevision;
    private string _shownNewThreadDraftId = Guid.NewGuid().ToString("N");
    private NewThreadDraftPreferences? _shownNewThreadPreferences;
    private bool _restoringNewThreadDraft;
    private (string Location, string Host)? _shownNewThreadScope;
    private int _newThreadDraftContext;
    private int _newThreadDraftEditVersion;

    private bool NewThreadScopeIsCurrent(ProjectOption project) => _shownNewThreadScope ==
        (project.Location, project.Configuration.RemoteHost ?? "");

    partial void OnOverlayChanged(WorkspaceOverlay oldValue, WorkspaceOverlay newValue)
    {
        if (newValue == WorkspaceOverlay.NewThread) OnPropertyChanged(nameof(NewThreadExecutionEnvironments));
        if (oldValue == WorkspaceOverlay.NewThread)
        {
            FlushNewThreadDraft();
            _newThreadDraftContext++;
            _newThreadExecutionRoute = null;
        }
    }

    partial void OnNewThreadPromptChanged(string value) => QueueNewThreadDraft();
    partial void OnNewThreadBranchChanged(string? value)
    {
        if (!_restoringNewThreadDraft) NewThreadWorktreeOptions?.SetBranchRequest(value is not null);
        QueueNewThreadDraft();
    }

    partial void OnNewThreadProviderChanged(ProviderInstanceInfo? value)
    {
        // Replacing the catalog can temporarily clear the ComboBox selection.
        if (value is not null) QueueNewThreadDraft(useSavedModel: false);
    }

    partial void OnNewThreadWorktreeOptionsChanged(WorktreeDraftOptions? oldValue, WorktreeDraftOptions? newValue)
    {
        if (oldValue is not null) oldValue.PropertyChanged -= OnNewThreadOptionsChanged;
        if (newValue is not null) newValue.PropertyChanged += OnNewThreadOptionsChanged;
        OnPropertyChanged(nameof(CanCreateThread));
    }

    private void OnNewThreadOptionsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, NewThreadWorktreeOptions)) return;
        if (args.PropertyName == nameof(WorktreeDraftOptions.WorktreeBlocked)) OnPropertyChanged(nameof(CanCreateThread));
        if (args.PropertyName == nameof(WorktreeDraftOptions.WorkspaceMode) &&
            sender is WorktreeDraftOptions { WorkspaceMode.Value: "local" } options && NewThreadBranch is { } branch)
        {
            // Current checkout supersedes a sidebar request, but retain its base in the draft.
            options.RestoreBaseBranch(branch, null);
            NewThreadBranch = null;
        }
        if (args.PropertyName is nameof(WorktreeDraftOptions.WorkspaceMode) or nameof(WorktreeDraftOptions.BaseBranch) or
            nameof(WorktreeDraftOptions.RepositoryOverride)) QueueNewThreadDraft();
    }

    private void QueueNewThreadDraft(bool useSavedModel = true)
    {
        if (_restoringNewThreadDraft || !IsNewThreadOpen || NewThreadProject is not { IsArchived: false } project ||
            !NewThreadScopeIsCurrent(project)) return;
        _newThreadDraftEditVersion++;
        if (PersistentEngine is null) return;

        var prior = CurrentNewThreadPreferences(project);
        var provider = NewThreadProvider;
        var selection = provider is not null ? ChooseNewThreadModel(project, provider, useSavedModel) : null;
        // Do not replace an unavailable saved model just because its catalog is loading.
        var keepPrior = useSavedModel && prior?.Selection is not null && (provider is null || !prior.MatchesProvider(provider));
        var branch = NewThreadBranch ?? NewThreadWorktreeOptions?.BaseBranch;
        _shownNewThreadPreferences = new(project.Location, project.Configuration.RemoteHost,
            keepPrior ? prior!.Selection : selection,
            keepPrior ? prior!.ProviderHost : provider?.Configuration?.RemoteHost,
            NewThreadWorktreeOptions?.WorkspaceOverride, string.IsNullOrWhiteSpace(branch) ? null : branch.Trim(),
            NewThreadBranch is not null, NewThreadWorktreeOptions?.RepositoryOverride,
            NewThreadBranch is null ? NewThreadWorktreeOptions?.SelectedBaseReference : null);
        _pendingNewThreadDraft = (project.Id, NewThreadPrompt, _shownNewThreadDraftRevision, _shownNewThreadPreferences);
        if (NewThreadPrompt.Length == 0 && !_shownNewThreadPreferences.HasChoice)
        {
            FlushNewThreadDraft();
            return;
        }

        if (_newThreadDraftTimer is null)
        {
            _newThreadDraftTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _newThreadDraftTimer.Tick += (_, _) => FlushNewThreadDraft();
        }
        _newThreadDraftTimer.Stop();
        _newThreadDraftTimer.Start();
    }

    private NewThreadDraftPreferences? CurrentNewThreadPreferences(ProjectOption project) =>
        _shownNewThreadPreferences is { } saved && saved.MatchesProject(project.Location, project.Configuration.RemoteHost) ? saved : null;

    private ModelSelection? ChooseNewThreadModel(ProjectOption project, ProviderInstanceInfo provider, bool useSavedModel = true)
    {
        if (useSavedModel && CurrentNewThreadPreferences(project) is { } draft && draft.MatchesProvider(provider) &&
            draft.Selection is { } saved && provider.Models.FirstOrDefault(model => model.Id == saved.ModelId) is { } savedModel)
            return NewThreadDraftPreferences.ValidateSelectionOptions(saved, NewThreadCatalogOptions(project, provider, savedModel));

        var preferred = project.Configuration.DefaultModel;
        var current = string.Equals(SelectedProvider?.Configuration?.RemoteHost ?? "",
            provider.Configuration?.RemoteHost ?? "", StringComparison.Ordinal) ? CurrentSelection() : null;
        var model = provider.Models.FirstOrDefault(item => provider.InstanceId == preferred?.InstanceId && provider.Driver == preferred.Driver &&
                item.Id == preferred.ModelId)
            ?? provider.Models.FirstOrDefault(item => provider.InstanceId == current?.InstanceId && provider.Driver == current.Driver &&
                item.Id == current.ModelId)
            ?? provider.Models.FirstOrDefault();
        if (model is null) return null;
        var descriptor = NewThreadCatalogOptions(project, provider, model);
        return NewThreadDraftPreferences.ChooseCatalogSelection(provider.InstanceId, descriptor, preferred, current);
    }

    private ModelDescriptor NewThreadCatalogOptions(ProjectOption project, ProviderInstanceInfo provider, ModelDescriptor model) =>
        // Refine the current catalog only with options probed for this exact
        // provider, model and directory. Opening Cmd+N never probes a provider.
        _pickerModelOptions.GetValueOrDefault((provider, model.Id, project.Location)) ?? model;

    private void FlushNewThreadDraft()
    {
        _newThreadDraftTimer?.Stop();
        if (_pendingNewThreadDraft is not { } draft || PersistentEngine is not { } store) return;

        _pendingNewThreadDraft = null;
        try
        {
            if (draft.Body.Length == 0 && draft.Preferences?.HasChoice != true)
            {
                if (draft.PreviousRevision is { } previous && store.TryDeleteNewThreadDraft(draft.ProjectId, previous) &&
                    NewThreadProject?.Id == draft.ProjectId)
                    _shownNewThreadDraftRevision = null;
                return;
            }
            var revision = store.WriteNewThreadDraft(draft.ProjectId, draft.Body, draft.PreviousRevision, draft.Preferences,
                _shownNewThreadDraftId);
            if (revision is not null && NewThreadProject?.Id == draft.ProjectId) _shownNewThreadDraftRevision = revision;
        }
        catch (DbException ex)
        {
            Trace.TraceWarning("Could not save the local new conversation draft: {0}", ex.ErrorCode);
        }
    }

    private void RestoreNewThreadDraft(ProjectOption? project)
    {
        FlushNewThreadDraft();
        _newThreadDraftContext++;
        _restoringNewThreadDraft = true;
        try
        {
            NewThreadDraftState? draft = null;
            try
            {
                if (project is { IsArchived: false }) draft = PersistentEngine?.ReadNewThreadDraft(project.Id);
            }
            catch (DbException ex)
            {
                Trace.TraceWarning("Could not read the local new conversation draft: {0}", ex.ErrorCode);
            }
            _shownNewThreadDraftRevision = draft?.Revision;
            _shownNewThreadDraftId = draft?.DraftId ?? Guid.NewGuid().ToString("N");
            _shownNewThreadScope = project is null ? null : (project.Location, project.Configuration.RemoteHost ?? "");
            _shownNewThreadPreferences = draft?.Preferences;
            NewThreadPrompt = draft?.Body ?? "";
            var preferences = project is null ? null : CurrentNewThreadPreferences(project);
            var options = CreateWorktreeOptions(project, preferences?.SelectedRepositories,
                load: _newThreadExecutionRoute is not { Host.Length: > 0 });
            // Restore the user's actual input. Validate before any worktree is created,
            // never silently replace an invalid or removed ref with the default branch.
            var branch = preferences?.BaseBranch;
            NewThreadBranch = preferences?.SidebarBranch == true ? branch : null;
            if (options is not null && preferences is not null)
            {
                if (NewThreadBranch is not null) options.SetBranchRequest(true);
                else if (preferences.WorkspaceOverride == true) options.SelectWorktree();
                else options.WorkspaceMode = options.WorkspaceModes.First(mode =>
                    mode.Value == (preferences.WorkspaceOverride == false ? "local" : null));
                options.RestoreBaseBranch(preferences.SidebarBranch ? "" : branch,
                    preferences.SidebarBranch ? null : preferences.SelectedBaseReference);
            }
            NewThreadWorktreeOptions = options;
            SelectNewThreadProvider();
        }
        finally { _restoringNewThreadDraft = false; }
    }

    internal sealed record NewThreadPromptShareTarget(string ProjectId, string Location, string DraftId,
        string? Revision, int Context, int Edit);

    internal NewThreadPromptShareTarget? CaptureNewThreadPromptShareTarget() =>
        PersistentEngine is not null && IsNewThreadOpen && !_creatingThread && NewThreadPrompt.Length == 0 &&
        _pendingNewThreadDraft is null && NewThreadProject is { IsArchived: false, IsRemote: false, Location.Length: > 0 } project &&
        NewThreadScopeIsCurrent(project)
            ? new(project.Id, project.Location, _shownNewThreadDraftId, _shownNewThreadDraftRevision,
                _newThreadDraftContext, _newThreadDraftEditVersion)
            : null;

    internal PromptShareDraftStatus ApplyNewThreadPromptShare(NewThreadPromptShareTarget target, PromptSharePreview preview)
    {
        if (CaptureNewThreadPromptShareTarget() != target || PersistentEngine is not { } store)
            return NewThreadPrompt.Length == 0 ? PromptShareDraftStatus.DestinationChanged : PromptShareDraftStatus.DraftOccupied;

        try
        {
            var revision = store.TrySeedEmptyNewThreadDraft(target.ProjectId, target.Location, target.DraftId,
                target.Revision, preview.Body);
            if (revision is null) return PromptShareDraftStatus.DestinationUnavailableOrOccupied;
            _shownNewThreadDraftRevision = revision;
            _newThreadDraftEditVersion++;
            _restoringNewThreadDraft = true;
            try { NewThreadPrompt = preview.Body; }
            finally { _restoringNewThreadDraft = false; }
            return PromptShareDraftStatus.Applied;
        }
        catch (DbException ex)
        {
            Trace.TraceWarning("Could not apply the reviewed local new conversation draft: {0}", ex.ErrorCode);
            return PromptShareDraftStatus.DestinationUnavailableOrOccupied;
        }
    }

    private async Task VerifyNewThreadBaseBranchAsync(ProjectOption project, string branch, IReadOnlyList<string> repositories)
    {
        if (PersistentEngine is null || project.Location.Length == 0) return;
        var machine = ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var checkout = await new GitWorkspaceService(machine).GetRepositoryRootAsync(project.Location, timeout.Token);
        var worktrees = new WorktreeManager(machine);
        if (checkout is not null && await worktrees.ResolveWorktreeBaseCommitAsync(checkout, branch, timeout.Token) is not null) return;
        if (checkout is null)
            foreach (var repository in repositories)
                if (await worktrees.ResolveWorktreeBaseCommitAsync(repository, branch, timeout.Token) is not null) return;

        throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.IsEnglish
            ? "Base ref \"{0}\" does not resolve to a commit in project \"{1}\". Choose an existing branch or clear the override."
            : "项目“{1}”中的基准引用“{0}”无法解析为提交。请选择现有分支，或清空覆盖。", branch, project.Name));
    }

    private bool MoveNewThreadDraft(string projectId, string threadId, string body, string? revision)
    {
        try
        {
            return PersistentEngine?.TransferNewThreadDraft(projectId, threadId, body, revision) == false;
        }
        catch (DbException ex)
        {
            Trace.TraceWarning("Could not transfer the local new conversation draft: {0}", ex.ErrorCode);
            return true;
        }
    }
}
