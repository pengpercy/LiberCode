using LiberCode.Providers;
using Avalonia.Input;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<(string Project, string? Thread, string Action, string? ProjectRun), (TerminalTab Terminal, bool StopOnSettle)>
        _projectActionTerminals = [];
    public IReadOnlyList<ProjectOption> AvailableProjects => Projects.Where(project => !project.IsArchived)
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

    private void SaveProjectConfiguration(ProjectOption project, ProjectConfiguration configuration)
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
        PersistentEngine?.WriteSettings(updates.Select(entry => (ProjectConfiguration.SettingKey(entry.Key.Id), entry.Value.Serialize())));
        foreach (var (member, settings) in updates)
        {
            member.ApplyConfiguration(settings);
            if (settings.Archived) CancelOwnedProjectActionTerminals(member.Id);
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
            if (DraftProject?.IsArchived == true) DraftProject = null;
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
        if (changedFolders && CurrentProject == project)
        {
            _composerFiles = null;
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

    private void ApplyProjectDefaultModel(ModelSelection? selection)
    {
        if (selection is not null &&
            ProvidersForProject(CurrentProject).FirstOrDefault(provider => provider.InstanceId == selection.InstanceId) is { } provider &&
            HasUsablePickerModels(provider) && FindPickerModel(provider, selection.ModelId) is { } model)
        {
            SetModel(provider, model, selection.Effort, selection.ServiceTier, selection.Thinking, selection.Ultracode, restoreTier: true, contextWindow: selection.ContextWindow);
        }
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

    internal bool TryRunProjectShortcut(KeyEventArgs args)
    {
        if (CurrentProject is not { } project || IsOverlayOpen || IsModelPickerOpen) return false;
        if (args.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift || args.Key is Key.ImeProcessed or Key.DeadCharProcessed)
            return false;
        foreach (var action in Settings.ActionsFor(project))
        {
            if (action.Shortcut is not { } shortcut) continue;
            KeyGesture gesture;
            try { gesture = KeyGesture.Parse(shortcut); }
            catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException) { continue; }
            if (!gesture.Matches(args)) continue;
            RunSelectedProjectAction(project, action);
            return true;
        }
        return false;
    }

    private void OpenActionTerminal(ProjectOption project, ProjectAction action, string directory, string? threadId)
    {
        if (!IsStaticPreview && (string.IsNullOrWhiteSpace(directory) || !project.IsRemote && !Directory.Exists(directory)))
        {
            ShowInspectorFeedback(UiText.T("项目目录不可用。"));
            return;
        }
        var terminalId = $"terminal-{_nextTerminal++}";
        // Repeating a conversation action replaces its prior terminal as before.
        // Project-root actions remain separately runnable and are now owned too.
        var owner = (project.Id, threadId, action.Id, threadId is null ? terminalId : null);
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
        terminal.Dispose();
        if (ActiveTerminal == terminal) ActiveTerminal = Terminals.LastOrDefault();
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
        if (_threadUiStates.GetValueOrDefault(thread.ThreadId)?.WorktreePath is { } path)
            foreach (var action in Settings.ActionsFor(project).Where(action => action.RunOnSettle))
                OpenActionTerminal(project, action, path, thread.ThreadId);
    }

    private async Task RunProjectSetupActionsAsync(ProjectOption project, string threadId, string path)
    {
        foreach (var action in Settings.ActionsFor(project).Where(action => action.RunOnWorktreeCreate))
        {
            if (action.Async || IsStaticPreview)
            {
                OpenActionTerminal(project, action, path, threadId);
                continue;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            await ProjectSetupAction.RunAsync(ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost),
                path, action, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            OpenActionPreview(project, action, path);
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

    private async Task<ManagedProjectWorktree?> PrepareProjectWorktreeAsync(ProjectOption project, string? baseBranch,
        IReadOnlySet<string>? repositories = null, bool? worktreeOverride = null)
    {
        if (PersistentEngine is not { } store || project.Location.Length == 0 || worktreeOverride == false) return null;
        var machine = ProviderSetup.ProjectMachineFor(project.Configuration.RemoteHost);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(12));
        var projectFile = await ProjectFileResult.ReadAsync(machine, project.Location, timeout.Token);
        if (worktreeOverride != true && repositories is null && baseBranch is null)
        {
            string? checkoutRoot = null;
            if (!machine.IsRemote || Settings.HasRegisteredSshHost(machine.Host))
            {
                try { checkoutRoot = await new GitWorkspaceService(machine).GetRepositoryRootAsync(project.Location, timeout.Token); }
                catch (System.ComponentModel.Win32Exception) { /* A non-Git folder can still open in the current checkout. */ }
            }
            var mode = ProjectConfiguration.ResolveThreadWorkspace(project.Configuration.Workspace, projectFile.File?.DefaultThreadEnvMode,
                Settings.DeviceThreadWorkspace, Settings.EnvironmentThreadWorkspace(project.Configuration.RemoteHost),
                Settings.CheckoutThreadWorkspace(checkoutRoot, machine.Host));
            if (mode != "worktree")
            {
                if (machine.IsRemote && projectFile.Error is { } error) throw new IOException(error);
                return null;
            }
        }
        if (projectFile.Error is { } failure) throw new IOException($"t3.json: {failure}");
        var branch = $"libercode/session-{Guid.NewGuid():N}";
        var manager = await WorktreeManagerForAsync(machine, timeout.Token);
        ManagedProjectWorktree? planned = null;
        try
        {
            var configuration = project.Configuration;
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

    private async Task<(ThreadRecord Thread, ComposerSubmission Submission)?> CreateProjectThreadFromComposerAsync(ProjectOption project, ModelSelection selection,
        ComposerSubmission submission, ProjectComposerDraftSnapshot? starterDraft)
    {
        var prompt = submission.Text;
        var context = ProjectDraftId;
        var ownerHost = project.Configuration.RemoteHost;
        var originalText = ComposerText;
        var mode = ActiveRuntimeMode;
        var interaction = _draftInteractionMode;
        _creatingThread = true;
        OnPropertyChanged(nameof(CanCreateThread));
        try
        {
            var options = DraftProject == project ? ComposerWorktreeOptions : null;
            var worktree = await PrepareProjectWorktreeAsync(project, options?.BaseBranchOverride,
                options?.SelectedRepositories, options?.WorkspaceOverride);
            if (!Projects.Contains(project) || project.IsArchived) return null;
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
            var created = _engine.CreateThread(project.Id, project.Name, TitleFromPrompt(prompt), selection, mode);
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
