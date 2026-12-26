using LiberCode.Providers;
using Avalonia.Input;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

internal sealed class UnreadableProjectSettingsException() : IOException(UiText.T("无法读取项目设置，未保存更改。")) { }

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<(string Project, string? Thread, string Action, string? ProjectRun), (TerminalTab Terminal, bool StopOnSettle)>
        _projectActionTerminals = [];
    private readonly Dictionary<TerminalTab, (ProjectActionRoute Route, ProjectAction Action)> _activeLifecycleActions = [];
    public IReadOnlyList<ProjectOption> AvailableProjects => Projects.Where(project => !project.IsArchived && project.Id != ScratchProjectId)
        .OrderByDescending(project => project.Configuration.Pinned).ToArray();

    private ProjectConfiguration? LocalCheckoutSettings(string directory) =>
        CurrentProject is { IsRemote: false } project && ProjectWorkspace.PathComparer.Equals(project.Location, directory)
            ? project.Configuration : null;

    internal Func<string?, string, CancellationToken, Task<GitCheckoutIdentity?>> ProjectCheckoutIdentityReader { get; set; } =
        static (host, directory, token) => new GitWorkspaceService(ProviderSetup.ProjectMachineFor(host))
            .ReadCheckoutIdentityAsync(directory, token);

    private async Task ReadProjectIdentityAsync(ProjectOption project)
    {
        if (_hostLifetime.IsCancellationRequested) return;
        var host = project.Configuration.RemoteHost;
        var directory = project.Location;
        var read = ProjectCheckoutIdentityReader;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var identity = await Task.Run(() => read(host, directory, timeout.Token), timeout.Token);
            if (timeout.IsCancellationRequested || !Projects.Contains(project) || project.Configuration.RemoteHost != host)
                return;
            project.CheckoutIdentity = identity;
            OnPropertyChanged(nameof(AvailableProjects));
            UpdateThreadRows();
            Settings.RefreshProjectCheckouts();
            Settings.RefreshCheckoutScopeTargets();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or OperationCanceledException) { }
    }

    private Task<bool> VerifyRemoteCheckoutAsync(ProjectOption project, string root, CancellationToken token) =>
        new GitWorkspaceService(ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost))
            .IsCheckoutRootAsync(project.Location, root, token);

    private void SaveProjectConfiguration(ProjectOption project, ProjectConfiguration configuration) =>
        SaveProjectConfigurationCore(project, configuration, addingAction: false);

    private void SaveProjectConfigurationCore(ProjectOption project, ProjectConfiguration configuration, bool addingAction,
        ProjectConfiguration? inheritedActionsBaseline = null)
    {
        if (!Projects.Contains(project))
            throw new IOException(UiText.T("项目已移除。"));
        var before = project.Configuration;
        var changedFolders = before.Folders != configuration.Folders;
        var updates = new Dictionary<ProjectOption, ProjectConfiguration> { [project] = configuration };
        if (before.Title != configuration.Title || before.Pinned != configuration.Pinned || before.Archived != configuration.Archived)
            foreach (var member in Projects.Where(item => item != project && item.GroupKey == project.GroupKey))
                updates[member] = member.Configuration with
                {
                    Title = before.Title != configuration.Title ? configuration.Title : member.Configuration.Title,
                    Pinned = before.Pinned != configuration.Pinned ? configuration.Pinned : member.Configuration.Pinned,
                    Archived = before.Archived != configuration.Archived ? configuration.Archived : member.Configuration.Archived
                };
        var beforeDisabled = before.DisabledProviderInstances ?? [];
        var afterDisabled = configuration.DisabledProviderInstances ?? [];
        var providerOverridesChanged = !beforeDisabled.SequenceEqual(afterDisabled, StringComparer.Ordinal);
        List<(string Id, ProjectConfiguration Configuration)>? providerGroupBaselines = null;
        List<(string Id, string Location)>? providerGroupLocations = null;
        if (providerOverridesChanged && !addingAction && !project.IsRemote && !project.IsArchived &&
            (configuration with { DisabledProviderInstances = before.DisabledProviderInstances }) == before)
        {
            var added = afterDisabled.Except(beforeDisabled, StringComparer.Ordinal).ToArray();
            if (added is [var instanceId] && !string.IsNullOrEmpty(instanceId) &&
                !beforeDisabled.Except(afterDisabled, StringComparer.Ordinal).Any())
            {
                // A shared remote can group independent clones for display. It
                // must not authorize writing their independent local settings.
                if (project.CheckoutIdentity?.LocalCommonDirectory is { Length: > 0 } commonDirectory)
                {
                    var group = project.GroupKey;
                    foreach (var member in Projects.Where(member => !ReferenceEquals(member, project) &&
                        !member.IsRemote && !member.IsArchived && member.GroupKey == group &&
                        string.Equals(member.CheckoutIdentity?.LocalCommonDirectory, commonDirectory, StringComparison.Ordinal)))
                    {
                        var baseline = member.Configuration;
                        (providerGroupBaselines ??= [(project.Id, before)]).Add((member.Id, baseline));
                        (providerGroupLocations ??= [(project.Id, project.Location)]).Add((member.Id, member.Location));
                        if (baseline.IsProviderDisabled(instanceId)) continue;
                        updates[member] = baseline with
                        {
                            DisabledProviderInstances = (baseline.DisabledProviderInstances ?? [])
                                .Append(instanceId).OrderBy(id => id, StringComparer.Ordinal).ToArray()
                        };
                    }
                }
            }
        }

        if (PersistentEngine?.TryWriteProjectConfigurations(updates.Select(entry => (entry.Key.Id, entry.Value)),
            addingAction ? (project.Id, before) : null, inheritedActionsBaseline,
            providerGroupBaselines: providerGroupBaselines, providerGroupLocations: providerGroupLocations) == false)
        {
            if (addingAction) throw new IOException(UiText.T("项目操作已在另一窗口变更或无法读取，请重新打开设置后重试。"));
            throw new UnreadableProjectSettingsException();
        }
        foreach (var (member, settings) in updates)
        {
            member.ApplyConfiguration(settings);
            if (settings.Archived) CancelOwnedProjectActionTerminals(member.Id);
            else
                foreach (var (terminal, run) in _activeLifecycleActions.Where(entry => entry.Value.Route.ProjectId == member.Id).ToArray())
                    if (!LifecycleActionIsCurrent(run.Route, run.Action)) RemoveActionTerminal(terminal);
        }
        if (providerOverridesChanged)
        {
            OnPropertyChanged(nameof(SessionProviders));
            OnPropertyChanged(nameof(NewThreadProviders));
            OnPropertyChanged(nameof(CanCreateThread));
            if (CurrentProject is { } current && updates.ContainsKey(current)) RefreshPicker();
        }
        if (before.Title != configuration.Title || before.Pinned != configuration.Pinned)
            Settings.RefreshOrderedProjectOptions();
        if (before.Archived != configuration.Archived || before.Pinned != configuration.Pinned)
            RefreshNewThreadProjectOptions();
        OnPropertyChanged(nameof(AvailableProjects));
        OnPropertyChanged(nameof(CurrentProjectActions));
        UpdateThreadRows();
        if (before.DefaultModel != configuration.DefaultModel && DraftProject == project && ActiveThread is null && configuration.DefaultModel is { } model)
            ApplyProjectDefaultModel(model);
        if (before.CheckoutGrouping != configuration.CheckoutGrouping) Settings.RefreshProjectCheckouts();
        if (before.Archived != configuration.Archived) Settings.RefreshCheckoutScopeTargets();
        if (configuration.Archived && CurrentProject is { IsArchived: true })
        {
            if (DraftProject?.IsArchived == true)
            {
                if (ActiveThread is null) RestoreComposerDraft(ProjectDraftId, null);
                DraftProject = null;
            }
            if (ActiveThread is not null)
                ActiveThread = Threads.FirstOrDefault(thread => !_archivedThreads.Contains(thread.ThreadId) &&
                    Projects.Any(candidate => candidate.Id == thread.ProjectId && !candidate.IsArchived));
        }
        if (changedFolders || before.Workspace != configuration.Workspace ||
            !before.WorktreeExcludedRepositories.SequenceEqual(configuration.WorktreeExcludedRepositories))
        {
            if (_projectDraftWorktrees.TryGetValue(project.Id, out var draft)) _ = draft.LoadAsync(_hostLifetime.Token);
            if (NewThreadProject == project && NewThreadWorktreeOptions is { } options) _ = options.LoadAsync(_hostLifetime.Token);
        }
        SyncPreviewProject();
        if (changedFolders && (CurrentProject == project || ReferenceEquals(_composerFiles?.Owner, project)))
            _composerFiles = null;
        if (changedFolders && CurrentProject == project)
        {
            if (!project.IsRemote && IsComposerMenuOpen && _composerTrigger is { Prefix: '@' })
                DismissComposerSuggestions();
            RefreshLiveInspector();
        }
    }

    private void RemoveWorkspaceProjects(IReadOnlyList<ProjectOption> projects)
    {
        var ids = projects.Select(project => project.Id).ToHashSet(StringComparer.Ordinal);
        var threads = Threads.Where(thread => ids.Contains(thread.ProjectId)).ToArray();
        if (_creatingThread || _worktreeMaintenance.CurrentCount == 0 || threads.Any(IsRunning))
            throw new InvalidOperationException(UiText.T("请先停止此项目中正在运行的会话。"));
        foreach (var thread in threads)
            CancelThreadDeliveries(thread.ThreadId);
        PersistentEngine?.DeleteProjects(ids);
        foreach (var id in ids) CancelOwnedProjectActionTerminals(id);
        if (_engine is InMemoryOrchestrationEngine memory)
            foreach (var id in ids) memory.DeleteProject(id);

        if (ActiveThread is { } active && ids.Contains(active.ProjectId))
            ActiveThread = Threads.FirstOrDefault(thread => !ids.Contains(thread.ProjectId) &&
                !_archivedThreads.Contains(thread.ThreadId) && Projects.Any(project => project.Id == thread.ProjectId && !project.IsArchived));
        foreach (var thread in threads)
        {
            Threads.Remove(thread);
            _threadUiStates.Remove(thread.ThreadId);
            _archivedThreads.Remove(thread.ThreadId);
            _batchSelection.Remove(thread.ThreadId);
            _unreadThreads.Remove(thread.ThreadId);
            _drafts.Remove(thread.ThreadId);
            _pendingPickerSelections.Remove(thread.ThreadId);
            _draftAttachments.Remove(thread.ThreadId);
            _replyDrafts.Remove(thread.ThreadId);
            _queues.Remove(thread.ThreadId);
            _snoozes.Remove(thread.ThreadId);
            _autoSettleDisabled.Remove(thread.ThreadId);
            foreach (var turn in thread.Turns) _turnModels.Remove(turn.TurnId);
        }
        if (SideThread is { } side && ids.Contains(side.ProjectId)) SideThread = null;
        if (DraftProject is { } draftProject && ids.Contains(draftProject.Id))
        {
            if (ActiveThread is null) ClearComposer();
            if (ProjectDraftId is { } draft)
            {
                _drafts.Remove(draft);
                _draftAttachments.Remove(draft);
                _replyDrafts.Remove(draft);
            }
            DraftProject = null;
        }
        foreach (var project in projects)
        {
            var draft = ProjectDraftKey(project.Id);
            _drafts.Remove(draft);
            _draftAttachments.Remove(draft);
            _replyDrafts.Remove(draft);
            RememberProjectComposerRevision(project.Id, null);
            Projects.Remove(project);
            _projectDraftWorktrees.Remove(project.Id);
        }
        SyncPreviewProject();
        if (_preferredProjectFilter.Any(ids.Contains))
            SetProjectFilter(_preferredProjectFilter.Where(id => !ids.Contains(id)).ToArray());
        OnPropertyChanged(nameof(AvailableProjects));
        UpdateThreadRows();
    }

    // A local draft can mount before provider discovery. Only that visit may
    // consume the seed, never a started conversation or a moved draft's choice.
    private (ProjectOption Project, long Visit, ModelSelection Selection)? _pendingProjectModelSeed;

    private bool TryRestoreProjectModelSeed()
    {
        if (_pendingProjectModelSeed is not { } seed) return false;
        _pendingProjectModelSeed = null;
        if (ActiveThread is not null || DraftProject != seed.Project || ComposerDraftVisit != seed.Visit ||
            seed.Project.IsArchived || seed.Project.IsRemote || seed.Project.Configuration.DefaultModel != seed.Selection ||
            IsOrchestrationClosing || _creatingThread || IsMultiModel) return false;
        var owner = ProvidersForProject(seed.Project).FirstOrDefault(item => item.InstanceId == seed.Selection.InstanceId);
        return owner is not null && owner.Driver == seed.Selection.Driver &&
            string.IsNullOrEmpty(owner.Configuration?.RemoteHost) && ApplyProjectDefaultModel(seed.Selection);
    }

    private bool ApplyProjectDefaultModel(ModelSelection? projectDefault, ModelSelection? movedDraft = null)
    {
        _pendingProjectModelSeed = null;
        var selection = movedDraft ?? projectDefault;
        var provider = selection is null ? null : ProvidersForProject(CurrentProject)
            .FirstOrDefault(item => item.InstanceId == selection.InstanceId);
        if (selection is not null && provider is not null &&
            HasUsablePickerModels(provider) && FindPickerModel(provider, selection.ModelId) is { } model)
        {
            // An implicit local default must not replace the current choice with
            // a hidden model. A moved draft owns its explicit selection.
            if (movedDraft is null && CurrentProject is { IsRemote: false } &&
                IsProviderModelHidden(provider.InstanceId, model.Id)) return false;
            SetModel(provider, model, selection.Effort, selection.ServiceTier, selection.Thinking, selection.Ultracode, restoreTier: true, contextWindow: selection.ContextWindow);
            return true;
        }
        // A populated catalog that omitted the model is definitive, not a
        // reason to reapply the default on a later unrelated refresh.
        if (movedDraft is null && projectDefault is not null && IsNamedProjectDraft &&
            DraftProject is { IsRemote: false, IsArchived: false } draft &&
            (Providers.Count == 0 || provider is { Models.Count: 0 } && provider.Driver == projectDefault.Driver &&
                string.IsNullOrEmpty(provider.Configuration?.RemoteHost)))
            _pendingProjectModelSeed = (draft, ComposerDraftVisit, projectDefault);
        else if (CurrentProject is { IsRemote: true } project && SelectedProvider?.Configuration?.RemoteHost != project.Configuration.RemoteHost)
        {
            if (SessionProviders.FirstOrDefault(HasUsablePickerModels) is { } remoteProvider)
                SetModel(remoteProvider, remoteProvider.Models[0], remoteProvider.Models[0].DefaultEffort);
            else
            {
                SelectedProvider = null;
                SelectedModel = null;
                RefreshPicker();
                OnPropertyChanged(nameof(ActiveModelTriggerLabel));
            }
        }
        return false;
    }

    public IReadOnlyList<ScopedProjectAction> CurrentProjectActions
    {
        get
        {
            if (CurrentProject is not { IsArchived: false } project) return [];
            var route = CurrentProjectActionRoute(project);
            return Settings.ActionsFor(project).Select(action => new ScopedProjectAction(project, action, route)).ToArray();
        }
    }

    private ProjectActionRoute CurrentProjectActionRoute(ProjectOption project)
    {
        var thread = ActiveThread?.ProjectId == project.Id ? ActiveThread : null;
        var checkout = thread is null ? project.Location
            : _delegations.FindByChild(thread.ThreadId)?.WorkingDirectory is { Length: > 0 } delegated ? delegated
            : _threadUiStates.GetValueOrDefault(thread.ThreadId)?.WorktreePath is { Length: > 0 } worktree ? worktree
            : project.Location;
        return new(project.Id, thread?.ThreadId, checkout, project.Configuration.RemoteHost);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void RunCurrentProjectAction(ScopedProjectAction? request)
    {
        if (request?.Project is not { } project || !ReferenceEquals(project, CurrentProject) ||
            request.Route is not { } expected || !expected.Matches(CurrentProjectActionRoute(project))) return;
        RunSelectedProjectAction(project, request.Action);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void OpenProjectActions()
    {
        if (CurrentProject is { } project)
        {
            OpenProjectSettings(project);
            Settings.EditProjectActionCommand.Execute(null);
        }
    }

    private void RunSelectedProjectAction(ProjectOption project, ProjectAction action)
    {
        if (_hostLifetime.IsCancellationRequested || !Projects.Contains(project) || project.IsArchived ||
            !ProjectActionRoute.IsStillConfigured(action, Settings.ActionsFor(project))) return;
        if (_worktreeMaintenance.CurrentCount == 0)
        {
            ShowInspectorFeedback(UiText.T("工作树正在更新，请稍后再试。"));
            return;
        }
        var route = CurrentProjectActionRoute(project);
        OpenActionTerminal(project, action, route.Checkout, route.ThreadId);
    }

    // Query only: checking app shortcut priority must never start a project action.
    internal bool HasConfiguredProjectShortcut(KeyEventArgs args)
    {
        if (CurrentProject is not { IsArchived: false } project) return false;
        var chord = SettingsViewModel.ProjectChord(args.Key, args.KeyModifiers);
        return Settings.ActionsFor(project).Any(action => action?.Shortcut is { } shortcut &&
            SettingsViewModel.ReadProjectChord(shortcut) == chord);
    }

    internal bool TryRunProjectShortcut(KeyEventArgs args, bool terminalFocused, bool composingText)
    {
        if (CurrentProject is not { IsArchived: false } project || IsOverlayOpen || IsModelPickerOpen || terminalFocused || composingText)
            return false;
        var chord = SettingsViewModel.ProjectChord(args.Key, args.KeyModifiers);
        var action = ApplicationShortcutPolicy.ResolveProjectAction(Settings.ActionsFor(project), chord,
            SettingsViewModel.ReadProjectChord, OperatingSystem.IsMacOS(),
            Settings.ResolvePickerShortcut(args, pickerOpen: false) is not null, terminalFocused, composingText);
        if (action is null) return false;
        RunSelectedProjectAction(project, action);
        return true;
    }

    private void OpenActionTerminal(ProjectOption project, ProjectAction action, string directory, string? threadId)
    {
        if (!IsStaticPreview && (string.IsNullOrWhiteSpace(directory) || !project.IsRemote && !Directory.Exists(directory)))
        {
            ShowInspectorFeedback(UiText.T("项目目录不可用。"));
            return;
        }
        var terminalId = $"terminal-{_nextTerminal++}";
        // Repeat manual conversation actions, not lifecycle transcripts. Local
        // setup/settle uses the null run key; remote matching is unchanged.
        // Project-root actions still own a distinct generated terminal ID.
        var owner = (project.Id, threadId, action.Id, threadId is null ? terminalId : project.IsRemote ? null : "manual");
        if (_projectActionTerminals.Remove(owner, out var old))
            RemoveActionTerminal(old.Terminal);
        var terminal = new TerminalTab(terminalId, action.Name, "",
            IsStaticPreview ? null : directory, project.Configuration.RemoteHost);
        Terminals.Add(terminal);
        ActiveTerminal = terminal;
        if (!IsInspectorTerminal) IsTerminalOpen = true;
        _projectActionTerminals[owner] = (terminal, action.StopOnSettle);
        _ = terminal.RunCommandAsync(action.Command);
        OpenActionPreview(project, action, directory);
    }

    private void OpenActionPreview(ProjectOption project, ProjectAction action, string checkout)
    {
        if (PreviewProjectScope(project, checkout) is not { } source ||
            !SamePreviewScope(source, PreviewProjectScope(CurrentProject, ComposerDirectory(ActiveThread))))
            return;
        SyncPreviewProject();
        if (action.AutoOpenPreview && Uri.TryCreate(action.PreviewUrl, UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
        {
            PreviewAddress = url.AbsoluteUri;
            RefreshPreview();
            SelectInspectorTabCommand.Execute("Preview");
        }
    }

    private void CancelOwnedProjectActionTerminals(string projectId, string? threadId = null)
    {
        var owned = _projectActionTerminals.Keys.Where(key => key.Project == projectId &&
            (threadId is null || key.Thread == threadId)).ToArray();
        foreach (var key in owned)
            if (_projectActionTerminals.Remove(key, out var run)) RemoveActionTerminal(run.Terminal);
    }

    private void RemoveActionTerminal(TerminalTab terminal)
    {
        Terminals.Remove(terminal);
        _activeLifecycleActions.Remove(terminal);
        foreach (var owner in _projectActionTerminals.Where(entry => entry.Value.Terminal == terminal).Select(entry => entry.Key).ToArray())
            _projectActionTerminals.Remove(owner);
        terminal.Dispose();
        if (ActiveTerminal == terminal) ActiveTerminal = Terminals.LastOrDefault(CanShowActionTerminal);
    }

    private void RunProjectSettleActions(ThreadRecord thread)
    {
        var project = Projects.FirstOrDefault(item => item.Id == thread.ProjectId);
        if (project is null) return;
        foreach (var (key, running) in _projectActionTerminals.Where(entry => entry.Key.Thread == thread.ThreadId && entry.Value.StopOnSettle).ToArray())
        {
            _projectActionTerminals.Remove(key);
            RemoveActionTerminal(running.Terminal);
        }
        if (_threadUiStates.GetValueOrDefault(thread.ThreadId)?.WorktreePath is not { } path) return;
        var route = new ProjectActionRoute(project.Id, thread.ThreadId, path, project.Configuration.RemoteHost);
        foreach (var action in project.Configuration.Actions.Where(action => action.RunOnSettle && LifecycleActionIsCurrent(route, action)))
            _ = RunProjectLifecycleActionAsync(project, route, action, propagateFailure: false);
    }

    private ProjectActionRoute CurrentInteractiveTerminalRoute() =>
        new(CurrentProject?.Id ?? "", ActiveThread?.ThreadId, InspectorWorkingDirectory,
            CurrentProject?.Configuration.RemoteHost);

    internal (ProjectActionRoute Route, long Visit) CaptureInspectorTerminalFocusOwner() =>
        (CurrentInteractiveTerminalRoute(), _composerDraftVisit);

    internal bool CanFocusInspectorTerminal(TerminalTab terminal) => CanShowActionTerminal(terminal);

    internal bool OwnsInspectorCycleTerminal(TerminalTab terminal) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project &&
        ActiveThread is { LocalSideChatParentId: null } thread && thread.ProjectId == project.Id &&
        !_archivedThreads.Contains(thread.ThreadId) &&
        terminal is { LifecycleRoute: null, RemoteHost: null, InteractiveRoute: { Host: null } route } &&
        route.Matches(CurrentInteractiveTerminalRoute()) && Terminals.Contains(terminal) &&
        (ReferenceEquals(ActiveTerminal, terminal) || ReferenceEquals(SecondaryTerminal, terminal));

    internal bool OwnsLocalTerminalMouse(TerminalTab target) =>
        !IsStaticPreview && !IsOrchestrationClosing && (IsTerminalOpen || IsRightPanelOpen && IsInspectorTerminal) &&
        !IsOverlayOpen && !IsSettingsOpen && !IsModelPickerOpen && !IsComposerMenuOpen && !HasProviderQuestion &&
        !HasPendingPreviewAction && CurrentProject is { IsRemote: false, IsArchived: false } &&
        target is { CanReportLocalMouse: true, LifecycleRoute: null, RemoteHost: null, InteractiveRoute: { Host: null } route } &&
        route.Matches(CurrentInteractiveTerminalRoute()) && Terminals.Contains(target) &&
        (ReferenceEquals(ActiveTerminal, target) || ReferenceEquals(SecondaryTerminal, target));

    private bool CanShowActionTerminal(TerminalTab terminal)
    {
        if (terminal.LifecycleRoute is { } action)
            return CurrentProject is { } project && action.Matches(CurrentProjectActionRoute(project));
        var current = CurrentInteractiveTerminalRoute();
        if (terminal.InteractiveRoute is { } shell) return shell.Matches(current);
        return terminal.WorkingDirectory is not { } directory ||
            (terminal.RemoteHost == current.Host &&
             (current.Host is null ? ProjectWorkspace.PathComparer : StringComparer.Ordinal).Equals(directory, current.Checkout));
    }

    private bool LifecycleActionIsCurrent(ProjectActionRoute route, ProjectAction action) =>
        route is { Host: null, ThreadId: { Length: > 0 } thread } &&
        !IsStaticPreview && !IsScheduledWorker && !_hostLifetime.IsCancellationRequested && ProjectLifecycleProcess.IsSupported &&
        _delegations.FindByChild(thread) is null &&
        Projects.FirstOrDefault(project => project.Id == route.ProjectId) is { IsArchived: false } current &&
        current.Location.Length > 0 &&
        _threadUiStates.GetValueOrDefault(thread)?.WorktreePath is { Length: > 0 } checkout &&
        ProjectWorkspace.PathComparer.Equals(checkout, route.Checkout) &&
        Directory.Exists(route.Checkout) &&
        ProjectLifecycleConsent.IsApproved(current.Configuration, action, current.Id, current.Location);

    private async Task RunProjectSetupActionsAsync(ProjectOption project, string threadId, string path)
    {
        var route = new ProjectActionRoute(project.Id, threadId, path, project.Configuration.RemoteHost);
        foreach (var action in project.Configuration.Actions.Where(action => action.RunOnWorktreeCreate && LifecycleActionIsCurrent(route, action)))
        {
            var run = RunProjectLifecycleActionAsync(project, route, action, propagateFailure: !action.Async);
            if (!action.Async) await run;
        }
    }

    private async Task RunProjectLifecycleActionAsync(ProjectOption snapshot, ProjectActionRoute route, ProjectAction action,
        bool propagateFailure)
    {
        if (!LifecycleActionIsCurrent(route, action)) return;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        stop.CancelAfter(TimeSpan.FromMinutes(10));
        var owner = (route.ProjectId, route.ThreadId, action.Id, (string?)null);
        // Worktree create and settle may refer to the same action. Never replace
        // a running action owned by a different checkout or duplicate the same run.
        if (_projectActionTerminals.TryGetValue(owner, out var previous))
        {
            if (_activeLifecycleActions.ContainsKey(previous.Terminal)) return;
            RemoveActionTerminal(previous.Terminal);
        }
        var terminal = TerminalTab.ForProjectLifecycle($"terminal-{_nextTerminal++}", action.Name, route, stop.Cancel);
        _projectActionTerminals[owner] = (terminal, action.StopOnSettle);
        _activeLifecycleActions[terminal] = (route, action);
        Terminals.Add(terminal);
        terminal.AppendLifecycleText(UiText.T("正在运行…"));
        if (CanShowActionTerminal(terminal))
        {
            ActiveTerminal = terminal;
            if (!IsInspectorTerminal) IsTerminalOpen = true;
        }
        try
        {
            var result = await ProjectLifecycleProcess.RunAsync(route.Checkout, action.Command, stop.Token);
            if (!LifecycleActionIsCurrent(route, action) || stop.IsCancellationRequested) return;
            if (result.Output.Length > 0) terminal.AppendLifecycleText(result.Output);
            if (result.StdoutTruncated)
                terminal.AppendLifecycleStatus(UiText.T("标准输出已截断。"));
            if (result.StderrTruncated)
                terminal.AppendLifecycleStatus(UiText.T("错误输出已截断。"));
            terminal.AppendLifecycleStatus(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                UiText.T("终端已退出（退出码 {0}）。"), result.ExitCode));
            if (result.ExitCode != 0)
            {
                if (propagateFailure) throw new ProjectSetupActionException(result.ExitCode);
                return;
            }
            if (ActiveThread?.ThreadId == route.ThreadId) OpenActionPreview(snapshot, action, route.Checkout);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            if (Terminals.Contains(terminal)) terminal.AppendLifecycleText(UiText.T("操作已取消。"));
            if (propagateFailure) throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
            System.ComponentModel.Win32Exception or TimeoutException or PlatformNotSupportedException)
        {
            if (error is not ProjectSetupActionException && Terminals.Contains(terminal))
                terminal.AppendLifecycleText(UiText.T("无法运行项目初始化操作。"));
            if (propagateFailure) throw error as ProjectSetupActionException ?? new ProjectSetupActionException(null);
        }
        finally
        {
            _activeLifecycleActions.Remove(terminal);
            terminal.ReleaseLifecycleCancellation();
        }
    }

    private void ReportProjectSetupFailure(ProjectOption owner, string? ownerHost,
        ProjectSetupActionException error, string? draftContext = null, string? threadId = null, string? worktreePath = null)
    {
        if (CurrentProject is not { IsArchived: false } current || current.Id != owner.Id ||
            !string.Equals(current.Configuration.RemoteHost, ownerHost, StringComparison.Ordinal)) return;
        var paths = current.IsRemote ? StringComparer.Ordinal : ProjectWorkspace.PathComparer;
        if (!paths.Equals(current.Location, owner.Location)) return;

        if (threadId is { } id)
        {
            if (ActiveThread is not { } thread || thread.ThreadId != id ||
                worktreePath is null || !paths.Equals(ComposerDirectory(thread), worktreePath)) return;
        }
        else if (draftContext is null || ActiveThread is not null || ProjectDraftId != draftContext)
            return;

        AttachmentFeedback = error.ExitCode is { } code
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("项目初始化操作失败（退出码 {0}）。"), code)
            : UiText.T("无法运行项目初始化操作。");
    }

    internal Func<string, CancellationToken, Task>? PresentBlockedWorktreeLayout { get; set; }
    private sealed class WorktreeLayoutSendStoppedException : Exception { }

    private async Task<ManagedProjectWorktree?> PrepareProjectWorktreeAsync(ProjectOption project, string? baseBranch,
        IReadOnlySet<string>? repositories = null, bool? worktreeOverride = null, Func<bool>? canStart = null,
        Func<CancellationToken, Task>? reviewBlockedLayout = null)
    {
        if (PersistentEngine is not { } store || project.Location.Length == 0 || worktreeOverride == false) return null;
        var machine = ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(12));
        var projectFile = await ProjectFileResult.ReadAsync(machine, project.Location, timeout.Token);
        if (worktreeOverride != true && repositories is null && baseBranch is null &&
            !await ResolveProjectWorktreeDefaultAsync(project, machine, projectFile, timeout.Token))
        {
            if (machine.IsRemote && projectFile.Error is { } error) throw new IOException(error);
            return null;
        }
        if (projectFile.Error is { } failure) throw new IOException($"t3.json: {failure}");
        if (reviewBlockedLayout is not null && !machine.IsRemote && projectFile.File?.WorktreeLayout is { } layout &&
            !project.Configuration.IsLayoutApproved("create", layout.Create))
        {
            await reviewBlockedLayout(timeout.Token);
            // null here would send from the ordinary checkout. The blocked
            // review never authorizes a command or an automatic retry.
            throw new WorktreeLayoutSendStoppedException();
        }
        var branch = $"libercode/session-{Guid.NewGuid():N}";
        var manager = await WorktreeManagerForAsync(machine, timeout.Token);
        ManagedProjectWorktree? planned = null;
        try
        {
            var configuration = project.Configuration;
            // Both project-file resolution and manager acquisition can await.
            // Recheck the originating editor before scheduling a durable create.
            if (canStart is not null && !canStart()) return null;
            var workspace = await Task.Run(() =>
                manager.CreateAsync(project.Location, configuration, projectFile.File, branch, baseBranch, timeout.Token,
                    record =>
                    {
                        store.WriteManagedWorktree(project.Id, record);
                        planned = record;
                    }, repositories), timeout.Token);
            if (workspace.UsesCustomLayout) store.WriteManagedWorktree(project.Id, workspace);
            return workspace;
        }
        finally
        {
            if (planned is not null && !machine.IsRemote && !Directory.Exists(planned.Root))
                store.ForgetManagedWorktree(planned.ProjectPath);
            Settings.RefreshManagedWorktrees();
        }
    }

    private async Task<bool> ResolveProjectWorktreeDefaultAsync(ProjectOption project, ProjectMachine machine,
        ProjectFileResult projectFile, CancellationToken token)
    {
        string? checkoutRoot = null;
        if (!machine.IsRemote || Settings.HasRegisteredSshHost(machine.Host))
        {
            try { checkoutRoot = await new GitWorkspaceService(machine).GetRepositoryRootAsync(project.Location, token); }
            catch (System.ComponentModel.Win32Exception) { /* Non-Git folders can use the current checkout. */ }
        }
        var checkout = Settings.CheckoutThreadWorkspace(checkoutRoot, machine.Host);
        var mode = machine.IsRemote
            ? ProjectConfiguration.ResolveThreadWorkspace(project.Configuration.Workspace, projectFile.File?.DefaultThreadEnvMode,
                Settings.DeviceThreadWorkspace, Settings.EnvironmentThreadWorkspace(project.Configuration.RemoteHost), checkout)
            : ProjectConfiguration.ResolveLocalThreadWorkspace(project.Configuration.Workspace, projectFile.File?.DefaultThreadEnvMode,
                Settings.DeviceThreadWorkspace, checkout);
        return mode == "worktree";
    }

    internal Func<ProjectOption, Task<bool>>? ResolveMovedDraftWorkspaceOverride { get; set; }
    internal Func<ProjectOption, Func<bool>, Task<ManagedProjectWorktree?>>? PrepareMovedDraftWorktreeOverride { get; set; }

    private async Task<bool> ResolveMovedDraftWorkspaceAsync(ProjectOption project)
    {
        if (ResolveMovedDraftWorkspaceOverride is { } resolve) return await resolve(project);
        var machine = ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var file = await ProjectFileResult.ReadAsync(machine, project.Location, timeout.Token);
        if (file.Error is { } failure) throw new IOException($"t3.json: {failure}");
        return await ResolveProjectWorktreeDefaultAsync(project, machine, file, timeout.Token);
    }

    private async Task<(ThreadRecord Thread, ComposerSubmission Submission)?> CreateProjectThreadFromComposerAsync(ProjectOption project, ModelSelection selection,
        ComposerSubmission submission, ProjectComposerDraftSnapshot? starterDraft)
    {
        var prompt = submission.Text;
        var context = ProjectDraftId;
        var ownerHost = project.Configuration.RemoteHost;
        var originalText = ComposerText;
        var reviewVisit = ComposerDraftVisit;
        var layoutPresenter = PresentBlockedWorktreeLayout;
        var mode = ActiveRuntimeMode;
        var interaction = _draftInteractionMode;
        _creatingThread = true;
        OnPropertyChanged(nameof(CanCreateThread));
        try
        {
            var options = DraftProject == project ? ComposerWorktreeOptions : null;
            var store = PersistentEngine;
            var moved = options is not null && starterDraft?.Revision is not null &&
                store?.ReadProjectComposerDraftIdentity(project.Id)?.Model is not null;
            var location = project.Location;
            var attachments = submission.Attachments;
            var initialOverride = options?.WorkspaceOverride;
            var initialBranch = options?.BaseBranchOverride;
            var initialRepositories = options?.SelectedRepositories?.ToArray();
            bool ReviewStillOwned() => !_hostLifetime.IsCancellationRequested && !IsOrchestrationClosing &&
                ComposerDraftVisit == reviewVisit && ActiveThread is null && ReferenceEquals(DraftProject, project) &&
                Projects.Contains(project) &&
                !project.IsArchived && !project.IsRemote && project.Location == location && ProjectDraftId == context &&
                ComposerText == originalText && Attachments.SequenceEqual(attachments) && ReplyDraft == submission.ReplyTo &&
                CurrentSelection() == selection && ActiveRuntimeMode == mode && _draftInteractionMode == interaction &&
                ReferenceEquals(ComposerWorktreeOptions, options) && IsSameProjectComposerRevision(starterDraft);
            var tracksWorkspaceChoice = HasCenteredDraftWorkspaceOwner(project);
            var hasSavedWorkspaceChoice = HasPersistedCenteredDraftWorkspace(project);
            bool OriginalOptionsStillOwned() => initialOverride == options?.WorkspaceOverride &&
                initialBranch == options?.BaseBranchOverride &&
                ((initialRepositories is null && options?.SelectedRepositories is null) ||
                 (initialRepositories is not null && options?.SelectedRepositories?.SetEquals(initialRepositories) == true));
            bool OwnsSavedWorkspaceChoice() => !tracksWorkspaceChoice ||
                ReviewStillOwned() && OriginalOptionsStillOwned() && CanDispatchCenteredDraftWorkspace(project);
            var refusedSavedWorkspaceChoice = false;
            bool AllowSavedWorkspacePreparation()
            {
                if (OwnsSavedWorkspaceChoice()) return true;
                refusedSavedWorkspaceChoice = true;
                return false;
            }
            async Task PresentOwnedReviewAsync(Func<bool> current, CancellationToken token)
            {
                if (!token.IsCancellationRequested && ReviewStillOwned() && current() &&
                    layoutPresenter is not null && ReferenceEquals(PresentBlockedWorktreeLayout, layoutPresenter))
                    await layoutPresenter(project.Name, token);
            }
            bool MovedDraftStillOwned() => !_hostLifetime.IsCancellationRequested && ActiveThread is null &&
                DraftProject == project && Projects.Contains(project) && !project.IsArchived && !project.IsRemote &&
                project.Location == location && ProjectDraftId == context && ComposerText == originalText &&
                Attachments.SequenceEqual(attachments) && ReplyDraft == submission.ReplyTo && CurrentSelection() == selection &&
                ActiveRuntimeMode == mode && _draftInteractionMode == interaction &&
                !IsProjectProviderDisabled(project.Id, selection.InstanceId) &&
                ReferenceEquals(ComposerWorktreeOptions, options) && IsSameProjectComposerRevision(starterDraft) &&
                store?.ReadProjectComposerDraft(project.Id)?.Revision == starterDraft?.Revision;

            ManagedProjectWorktree? worktree;
            bool? chosenOverride = null;
            string? chosenBranch = null;
            string[]? chosenRepositories = null;
            bool MovedOptionsUnchanged() => chosenOverride == options?.WorkspaceOverride &&
                chosenBranch == options?.BaseBranchOverride &&
                ((chosenRepositories is null && options?.SelectedRepositories is null) ||
                 (chosenRepositories is not null && options?.SelectedRepositories?.SetEquals(chosenRepositories) == true));
            if (project.Id == ScratchProjectId)
            {
                if (!IsOwnedScratchProject(project) || !MovedDraftStillOwned()) return null;
                worktree = null;
            }
            else if (moved)
            {
                var useWorktree = options!.WorkspaceOverride ?? await ResolveMovedDraftWorkspaceAsync(project);
                if (!MovedDraftStillOwned()) return null;
                // A selection made while the default was loading supersedes it.
                chosenOverride = options.WorkspaceOverride;
                chosenBranch = options.BaseBranchOverride;
                chosenRepositories = options.SelectedRepositories?.ToArray();
                bool CanStartMovedWorktree() => MovedDraftStillOwned() && MovedOptionsUnchanged() &&
                    AllowSavedWorkspacePreparation();
                if (!(chosenOverride ?? useWorktree)) worktree = null;
                else if (PrepareMovedDraftWorktreeOverride is { } prepare) worktree = await prepare(project, CanStartMovedWorktree);
                else worktree = await PrepareProjectWorktreeAsync(project, chosenBranch,
                    chosenRepositories?.ToHashSet(ProjectWorkspace.PathComparer), worktreeOverride: true,
                    canStart: CanStartMovedWorktree,
                    reviewBlockedLayout: layoutPresenter is null ? null :
                        token => PresentOwnedReviewAsync(CanStartMovedWorktree, token));
                if (!CanStartMovedWorktree()) return null;
            }
            else worktree = await PrepareProjectWorktreeAsync(project, options?.BaseBranchOverride,
                options?.SelectedRepositories, options?.WorkspaceOverride,
                canStart: tracksWorkspaceChoice ? AllowSavedWorkspacePreparation : null,
                reviewBlockedLayout: layoutPresenter is null ? null :
                    token => PresentOwnedReviewAsync(OriginalOptionsStillOwned, token));
            // A stopped preparation also returns null. That is not permission
            // to send this explicitly independent draft from the current checkout.
            if (refusedSavedWorkspaceChoice || !OwnsSavedWorkspaceChoice() ||
                hasSavedWorkspaceChoice && worktree is null ||
                !Projects.Contains(project) || project.IsArchived) return null;
            if (submission.Attachments.Count > 0)
            {
                // Finish the verified attachment copy before creating the conversation or
                // consuming the only unsent draft. Providers then use the sent-file copy.
                submission = submission with
                {
                    PreparedAttachments = await PersistComposerAttachmentsAsync(submission, _hostLifetime.Token)
                };
                if (_hostLifetime.IsCancellationRequested || !Projects.Contains(project) || project.IsArchived) return null;
            }
            if (!OwnsSavedWorkspaceChoice() || moved && (!MovedDraftStillOwned() || !MovedOptionsUnchanged())) return null;
            if (project.Id == ScratchProjectId && (!IsOwnedScratchProject(project) || !MovedDraftStillOwned())) return null;
            // The title is presentation only. Keep the authored text and the
            // already prepared attachment untouched for storage and dispatch.
            var title = !submission.IsAgentWake && submission.ReplyTo is null && submission.Actions.Count == 0 &&
                string.IsNullOrWhiteSpace(originalText) && string.IsNullOrWhiteSpace(prompt) &&
                submission.Attachments is [{ IsImage: true }] &&
                submission.PreparedAttachments is [{ IsImage: true }]
                ? UiText.T("已附图片")
                : TitleFromPrompt(prompt);
            var created = _engine.CreateThread(project.Id, project.Name, title, selection, mode);
            if (interaction == InteractionMode.Plan)
                created = _engine.SetInteractionMode(created.ThreadId, interaction);
            if (worktree is not null)
                _threadUiStates[created.ThreadId] = new(false, false, false, null, true, null, worktree.Branch, worktree.ProjectPath);
            try
            {
                if (worktree is not null)
                    await RunProjectSetupActionsAsync(project, created.ThreadId, worktree.ProjectPath);
            }
            finally
            {
                Threads.Insert(0, created);
                PersistThreadOrder();
                UpdateThreadRows();
            }
            if (moved && (!MovedDraftStillOwned() || !MovedOptionsUnchanged())) return null;
            FlushComposerTextDraft();
            if (ActiveThread is null && ProjectDraftId == context && ComposerText == originalText &&
                IsSameProjectComposerRevision(starterDraft) &&
                Attachments.SequenceEqual(submission.Attachments) && ReplyDraft == submission.ReplyTo)
                ActiveThread = created;
            if (ReferenceEquals(_projectDraftWorktrees.GetValueOrDefault(project.Id), options))
            {
                _projectDraftWorktrees.Remove(project.Id);
                if (DraftProject == project) ShowComposerWorktreeOptions(project);
            }
            return (created, submission);
        }
        catch (WorktreeLayoutSendStoppedException) { return null; }
        catch (ProjectSetupActionException error)
        {
            ReportProjectSetupFailure(project, ownerHost, error, draftContext: context);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or System.Data.Common.DbException or InvalidDataException or OperationCanceledException)
        {
            if (context is not null && ActiveThread is null && ProjectDraftId == context &&
                ReferenceEquals(DraftProject, project) && project.Configuration.RemoteHost == ownerHost)
                AttachmentFeedback = ex is ComposerAttachmentPreparationException attachmentError
                    ? AttachmentSnapshotFeedback(attachmentError.Status, forSend: true)! : ex.Message;
            return null;
        }
        finally
        {
            _creatingThread = false;
            OnPropertyChanged(nameof(CanCreateThread));
        }
    }
}
