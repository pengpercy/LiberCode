using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal string? ThreadFolderPromotionAction(ThreadRecord thread)
    {
        if (IsStaticPreview || PersistentEngine is not { } store || IsRunning(thread) ||
            Projects.FirstOrDefault(project => project.Id == thread.ProjectId) is not { IsRemote: false, IsArchived: false })
            return null;
        try
        {
            if (_threadUiStates.GetValueOrDefault(thread.ThreadId)?.WorktreePath is { Length: > 0 } path)
                return store.ReadManagedWorktree(path) is null ? "将此文件夹设为独立项目" : null;
            return store.IsPromotedFolderProject(thread.ProjectId) ? "同步此项目下的计划任务" : null;
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal string? PromoteThreadFolder(ThreadRecord thread)
    {
        if (PersistentEngine is not { } store ||
            Threads.FirstOrDefault(item => item.ThreadId == thread.ThreadId) is not { } current ||
            Projects.FirstOrDefault(project => project.Id == current.ProjectId) is not { IsRemote: false, IsArchived: false } project)
            return null;
        var folder = _threadUiStates.GetValueOrDefault(current.ThreadId)?.WorktreePath ?? project.Location;
        if (string.IsNullOrWhiteSpace(folder) || Threads.Any(item => item.ProjectId == current.ProjectId && IsRunning(item) &&
            (item.ThreadId == current.ThreadId ||
              ProjectWorkspace.PathComparer.Equals(_threadUiStates.GetValueOrDefault(item.ThreadId)?.WorktreePath, folder))))
            return null;
        try
        {
            if (store.PromoteThreadFolder(current.ThreadId, current.ProjectId, folder) is not { } moved)
            {
                AttachmentFeedback = UiText.T("此文件夹不能提升为独立项目，原会话保持不变。");
                return null;
            }
            if (!Projects.Any(item => item.Id == moved.ProjectId))
                AddProjectOption(moved.ProjectId, moved.Title, current.DeviceLabel, moved.Folder);
            ThreadRecord? movedActive = null;
            foreach (var entry in moved.Threads)
            {
                var index = Threads.ToList().FindIndex(item => item.ThreadId == entry.ThreadId);
                if (index < 0) continue;
                if (_threadUiStates.TryGetValue(entry.ThreadId, out var cached))
                    _threadUiStates[entry.ThreadId] = cached with { WorktreePath = null };
                // The action changes project metadata, not the current thread model or timeline instance.
                var replacement = Threads[index] with { ProjectId = entry.ProjectId, ProjectName = entry.ProjectName,
                    ProjectMonogram = entry.ProjectMonogram };
                if (replacement != Threads[index]) Threads[index] = replacement;
                if (ActiveThread?.ThreadId == entry.ThreadId) movedActive = replacement;
            }
            if (movedActive is not null) ActiveThread = movedActive;
            RefreshNewThreadProjectOptions();
            Settings.RefreshOrderedProjectOptions();
            UpdateThreadRows();
            AttachmentFeedback = "";
            return moved.ProjectId;
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            AttachmentFeedback = UiText.T("未能确认文件夹提升结果。可以重新尝试，重复操作不会创建第二个项目。");
            return null;
        }
    }
}
