using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // A scratch conversation still needs a real working directory. The reserved
    // ID is never a null project (which would fall back to an unrelated checkout).
    private const string ScratchProjectId = ScratchProjectIdentity.Id;
    private const string ScratchLocationKey = "project.location:" + ScratchProjectId;
    private const string ScratchTokenKey = "desktop.scratch-directory-id";

    // A local hint, not authority to create a project or open a directory.
    // The project registration and scratch ownership remain the source of truth.
    private const string LastLocalStartProjectKey = "desktop.new-conversation.local-project";

    private bool IsRegisteredStartProject(SqliteOrchestrationEngine store, ProjectOption project)
    {
        // Another window may have removed, moved or archived this checkout
        // since its project picker was built. Never displace a valid hint with it.
        if (project.IsArchived || project.IsRemote || project.Id == "default-workspace" ||
            string.IsNullOrEmpty(project.Location) || !Projects.Contains(project)) return false;
        var settings = ProjectConfiguration.Read(store.ReadSetting(ProjectConfiguration.SettingKey(project.Id)));
        if (settings.Archived || !string.IsNullOrEmpty(settings.RemoteHost)) return false;
        return project.Id == ScratchProjectId ? IsOwnedScratchProject(project) :
            ProjectWorkspace.PathComparer.Equals(store.ReadSetting("project.location:" + project.Id), project.Location);
    }

    private void RememberLocalStartProject(ProjectOption? project)
    {
        if (PersistentEngine is not { } store || project is null) return;
        try
        {
            if (store.ReadSetting(LastLocalStartProjectKey) != project.Id && IsRegisteredStartProject(store, project))
                store.WriteSetting(LastLocalStartProjectKey, project.Id);
        }
        catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException)
        {
            // Navigation has committed. A failed preference write must not roll it back.
            System.Diagnostics.Trace.TraceWarning("Could not remember the local project: {0}", ex.GetType().Name);
        }
    }

    private ProjectOption? LastLocalStartProject(IEnumerable<ProjectOption> visible, bool includeScratch)
    {
        if (PersistentEngine is not { } store) return null;
        try
        {
            if (store.ReadSetting(LastLocalStartProjectKey) is not { Length: > 0 } id) return null;
            if (id == ScratchProjectId && !includeScratch) return null;
            var match = (id == ScratchProjectId ? Projects : visible).FirstOrDefault(project => project.Id == id);
            return match is not null && IsRegisteredStartProject(store, match) ? match : null;
        }
        catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool IsScratchDraft => IsProjectDraftOpen && DraftProject?.Id == ScratchProjectId;
    public bool IsNamedProjectDraft => IsProjectDraftOpen && !IsScratchDraft;
    public bool CanStartScratch => IsNamedProjectDraft && PersistentEngine is not null && DraftProject?.IsRemote == false;
    public string ConversationProjectName => ActiveThread?.ProjectName ??
        (IsScratchDraft ? UiText.T("无项目") : DraftProject?.Name ?? "LiberCode");
    public string DraftHeading => string.Format(UiText.T("要在 {0} 中构建什么？"), DraftProject?.Name);

    private void RefreshConversationStart()
    {
        OnPropertyChanged(nameof(IsScratchDraft));
        OnPropertyChanged(nameof(IsNamedProjectDraft));
        OnPropertyChanged(nameof(CanStartScratch));
        OnPropertyChanged(nameof(ConversationProjectName));
        OnPropertyChanged(nameof(DraftHeading));
        OnPropertyChanged(nameof(ConversationTitle));
    }

    internal bool ShouldOfferSidebarProjectPicker()
    {
        if (SidebarProjectScope.ResolveSelection(_preferredProjectFilter, IsProjectFilterAvailable).Length == 1)
            return false;
        var openGroups = NewThreadProjectOptions.Where(CanOpenPaletteDraft).Select(project => project.GroupKey)
            .Distinct().Take(2).Count();
        if (openGroups > 1) return true;
        // Ordinary New with only archived named local projects should show
        // the existing chooser, not silently allocate a scratch checkout.
        // Preserve existing open, remote, legacy and owned scratch contexts.
        if (openGroups != 0 || Projects.Any(project => project.Id == ScratchProjectId)) return false;
        var named = Projects.Where(project => project.Id != "default-workspace").ToArray();
        return named.Length != 0 && named.All(project => project.IsArchived && !project.IsRemote &&
            !string.IsNullOrEmpty(project.Location));
    }

    [RelayCommand]
    private Task OpenConversationStartAsync() => OpenConversationStartForAsync(PreferredNewThreadProject());

    internal bool CanOpenScratchConversation => PersistentEngine is not null && !_creatingThread &&
        !_hostLifetime.IsCancellationRequested && !IsRecordingVoice && !ComposerImportInProgress() &&
        !IsSavingCurrentComposerQueue;

    internal Task<bool> OpenScratchConversationAsync() =>
        OpenConversationStartForAsync(null, stillAllowed: () => CanOpenScratchConversation, moveProjectDraft: false);

    internal Task<bool> OpenConversationStartForAsync(ProjectOption? project, bool remember = true,
        Func<bool>? stillAllowed = null, bool moveProjectDraft = true)
    {
        if (stillAllowed?.Invoke() == false || _creatingThread || IsRecordingVoice || ComposerImportInProgress() || IsSavingCurrentComposerQueue)
            return Task.FromResult(false);
        if (project is { IsRemote: true })
        {
            // Keep the existing remote provider and checkout chooser.
            if (Projects.Contains(project) && !project.IsArchived) ShowNewThreadDraft(project);
            return Task.FromResult(false);
        }
        return SelectWorkspaceDestinationAfterDraftAsync(
            () => ActiveThread is null && ReferenceEquals(DraftProject, project),
            () =>
            {
                if (stillAllowed?.Invoke() == false || _creatingThread || _hostLifetime.IsCancellationRequested || IsRecordingVoice ||
                    ComposerImportInProgress() || IsSavingCurrentComposerQueue) return false;
                try
                {
                    var target = project ?? EnsureScratchProject();
                    if (target is null || !Projects.Contains(target) || target.IsArchived || target.IsRemote ||
                        target.Id == ScratchProjectId && !IsOwnedScratchProject(target))
                    {
                        AttachmentFeedback = UiText.T("无法打开本地工作区，原草稿已保留。");
                        return false;
                    }
                    if (moveProjectDraft && ActiveThread is null && DraftProject is { } source && source != target &&
                        (ComposerText.Length > 0 || Attachments.Count > 0 || ReplyDraft is not null))
                    {
                        // Use the existing revision, attachment and model ownership
                        // guards. A collision must not erase either project's draft.
                        MoveProjectComposerDraft(target);
                        if (DraftProject != target) return false;
                    }
                    else if (remember) OpenProjectDraft(target);
                    else DisplayProjectDraft(target);
                    RefreshSidebarProjectDraftRows();
                    if (IsRightPanelMaximized) IsRightPanelMaximized = false;
                    return true;
                }
                catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException)
                {
                    AttachmentFeedback = UiText.T("无法打开本地工作区，原草稿已保留。");
                    return false;
                }
            });
    }

    private static string ScratchPath(SqliteOrchestrationEngine store, Guid token) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(store.DatabasePath))!, $"scratch-{token:N}");

    private bool IsOwnedScratchProject(ProjectOption project)
    {
        if (PersistentEngine is not { } store || project.Id != ScratchProjectId || project.IsRemote || project.IsArchived ||
            !Guid.TryParseExact(store.ReadSetting(ScratchTokenKey), "N", out var token)) return false;
        var root = ScratchPath(store, token);
        return ProjectWorkspace.PathComparer.Equals(project.Location, root) &&
            ProjectWorkspace.PathComparer.Equals(store.ReadSetting(ScratchLocationKey), root) &&
            Directory.Exists(root) && !File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint);
    }

    private ProjectOption? EnsureScratchProject()
    {
        if (PersistentEngine is not { } store) return null;
        var current = Projects.FirstOrDefault(item => item.Id == ScratchProjectId);
        if (current is not null) return current;
        if (store.ReadSetting(ScratchLocationKey) is not null || store.ReadSetting(ScratchTokenKey) is not null ||
            store.ReadSetting(ProjectConfiguration.SettingKey(ScratchProjectId)) is not null) return null;
        var token = Guid.NewGuid();
        var root = ScratchPath(store, token);
        if (Path.Exists(root)) return null;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(root);
        else Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) return null;
        store.WriteSettings([(ScratchTokenKey, token.ToString("N")), (ScratchLocationKey, root)]);
        return AddProjectOption(ScratchProjectId, UiText.T("无项目"), "local", root);
    }
}
