using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // A scratch conversation still needs a real working directory. The reserved
    // ID is never a null project (which would fall back to an unrelated checkout).
    private const string ScratchProjectId = "libercode-local-scratch";
    private const string ScratchLocationKey = "project.location:" + ScratchProjectId;
    private const string ScratchTokenKey = "desktop.scratch-directory-id";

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

    [RelayCommand]
    private Task OpenConversationStartAsync() => OpenConversationStartForAsync(PreferredNewThreadProject());

    internal Task<bool> OpenConversationStartForAsync(ProjectOption? project)
    {
        if (_creatingThread || IsRecordingVoice || ComposerImportInProgress() || IsSavingCurrentComposerQueue)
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
                if (_creatingThread || _hostLifetime.IsCancellationRequested || IsRecordingVoice ||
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
                    if (ActiveThread is null && DraftProject is { } source && source != target &&
                        (ComposerText.Length > 0 || Attachments.Count > 0 || ReplyDraft is not null))
                    {
                        // Use the existing revision, attachment and model ownership
                        // guards. A collision must not erase either project's draft.
                        MoveProjectComposerDraft(target);
                        if (DraftProject != target) return false;
                    }
                    else OpenProjectDraft(target);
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
