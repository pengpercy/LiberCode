using System.Globalization;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal string? ConversationWorktreeDeletionHint(IReadOnlyList<ThreadRecord> selection)
    {
        if (selection.Count != 1 || IsStaticPreview || IsImportedPreview || IsOrchestrationClosing ||
            PersistentEngine is not { } store ||
            Threads.FirstOrDefault(row => row.ThreadId == selection[0].ThreadId) is not
                { ImportedConversation: null, LocalSideChatParentId: null, IsBorrowedWorktree: false } current ||
            Projects.FirstOrDefault(project => project.Id == current.ProjectId) is not { IsRemote: false } project ||
            _threadUiStates.GetValueOrDefault(current.ThreadId)?.WorktreePath is not { Length: > 0 } path)
            return null;
        var advisory = store.ReadManagedWorktreeDeletionAdvisory(current.ThreadId, project.Id, project.Location, path);
        if (advisory is null) return null;
        return advisory.OtherKnownConversations > 0
            ? string.Format(CultureInfo.CurrentCulture, GitPublicationText(
                "另有 {0} 个已保存会话使用相同登记工作树路径。本次删除不会直接移除工作树；自动清理仍遵循项目现有设置。",
                "{0} other saved conversations use the same registered worktree path. This deletion does not directly remove the worktree; existing project cleanup settings still apply."), advisory.OtherKnownConversations)
            : GitPublicationText("没有发现其他已保存会话使用相同登记工作树路径。本次删除不会直接移除工作树；自动清理仍遵循项目现有设置。",
                "No other saved conversation was found using the same registered worktree path. This deletion does not directly remove the worktree; existing project cleanup settings still apply.");
    }
}
