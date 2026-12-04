using System.ComponentModel;
using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private DispatcherTimer? _newThreadDraftTimer;
    private (string ProjectId, string Body, string? PreviousRevision, NewThreadDraftPreferences? Preferences)? _pendingNewThreadDraft;
    private string? _shownNewThreadDraftRevision;
    private NewThreadDraftPreferences? _shownNewThreadPreferences;
    private bool _restoringNewThreadDraft;
    private (string Location, string Host)? _shownNewThreadScope;
    private int _newThreadDraftContext;
    private int _newThreadDraftEditVersion;

    private bool NewThreadScopeIsCurrent(ProjectOption project) => _shownNewThreadScope ==
        (project.Location, project.Configuration.RemoteHost ?? "");

    partial void OnOverlayChanged(WorkspaceOverlay oldValue, WorkspaceOverlay newValue)
    {
        if (oldValue == WorkspaceOverlay.NewThread)
        {
            FlushNewThreadDraft();
            _newThreadDraftContext++;
        }
    }

    partial void OnNewThreadPromptChanged(string value) => QueueNewThreadDraft();
    partial void OnNewThreadBranchChanged(string? value) => QueueNewThreadDraft();

    partial void OnNewThreadProviderChanged(ProviderInstanceInfo? value)
    {
        // Replacing the catalog can temporarily clear the ComboBox selection.
        if (value is not null) QueueNewThreadDraft(useSavedModel: false);
    }

    partial void OnNewThreadWorktreeOptionsChanged(WorktreeDraftOptions? oldValue, WorktreeDraftOptions? newValue)
    {
        if (oldValue is not null) oldValue.PropertyChanged -= OnNewThreadOptionsChanged;
        if (newValue is not null) newValue.PropertyChanged += OnNewThreadOptionsChanged;
    }

    private void OnNewThreadOptionsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (ReferenceEquals(sender, NewThreadWorktreeOptions) &&
            args.PropertyName is nameof(WorktreeDraftOptions.WorkspaceMode) or nameof(WorktreeDraftOptions.BaseBranch) or nameof(WorktreeDraftOptions.RepositoryOverride))
            QueueNewThreadDraft();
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
            NewThreadBranch is not null, NewThreadWorktreeOptions?.RepositoryOverride);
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
        bool Matches(ModelSelection? selection) => selection is not null &&
            provider.InstanceId == selection.InstanceId && provider.Driver == selection.Driver && model.Id == selection.ModelId;
        bool AdvertisesEffort(string effort) => descriptor.EffortLevels.Contains(effort, StringComparer.OrdinalIgnoreCase);
        var effort = Matches(preferred) && AdvertisesEffort(preferred!.Effort) ? preferred!.Effort :
            Matches(current) && AdvertisesEffort(current!.Effort) ? current!.Effort : descriptor.DefaultEffort;
        ModelSelection candidate = Matches(current) ? current! with { Effort = effort } :
            new(provider.InstanceId, provider.Driver, model.Id, effort);
        return NewThreadDraftPreferences.ValidateSelectionOptions(candidate, descriptor);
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
            var revision = store.WriteNewThreadDraft(draft.ProjectId, draft.Body, draft.PreviousRevision, draft.Preferences);
            if (NewThreadProject?.Id == draft.ProjectId) _shownNewThreadDraftRevision = revision;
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
            _shownNewThreadScope = project is null ? null : (project.Location, project.Configuration.RemoteHost ?? "");
            _shownNewThreadPreferences = draft?.Preferences;
            NewThreadPrompt = draft?.Body ?? "";
            var preferences = project is null ? null : CurrentNewThreadPreferences(project);
            var options = CreateWorktreeOptions(project, preferences?.SelectedRepositories);
            // Restore the user's actual input. Validate before any worktree is created,
            // never silently replace an invalid or removed ref with the default branch.
            var branch = preferences?.BaseBranch;
            NewThreadBranch = preferences?.SidebarBranch == true ? branch : null;
            if (options is not null && preferences is not null)
            {
                options.WorkspaceMode = options.WorkspaceModes.First(mode =>
                    mode.Value == (preferences.WorkspaceOverride is { } worktree ? worktree ? "worktree" : "local" : null));
                options.BaseBranch = preferences.SidebarBranch ? "" : branch ?? "";
            }
            NewThreadWorktreeOptions = options;
            SelectNewThreadProvider();
        }
        finally { _restoringNewThreadDraft = false; }
    }

    private async Task VerifyNewThreadBaseBranchAsync(ProjectOption project, string branch, IReadOnlyList<string> repositories)
    {
        if (PersistentEngine is null || project.Location.Length == 0) return;
        var machine = ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var checkout = await new GitWorkspaceService(machine).GetRepositoryRootAsync(project.Location, timeout.Token);
        var worktrees = new WorktreeManager(machine);
        if (checkout is not null && await worktrees.ResolveCommitAsync(checkout, branch, timeout.Token) is not null) return;
        if (checkout is null)
            foreach (var repository in repositories)
                if (await worktrees.ResolveCommitAsync(repository, branch, timeout.Token) is not null) return;

        throw new InvalidOperationException(UiText.IsEnglish
            ? "The selected worktree base branch is unavailable. Choose an existing branch or clear the override."
            : "选定的工作树基准分支不可用，请选择现有分支或清空覆盖。");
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
