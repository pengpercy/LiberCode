using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private void AddThreadGoalMenu(ContextMenu menu, MainWindowViewModel workspace, ThreadRecord thread)
    {
        if (workspace.SupportsLocalThreadGoals)
            Add(menu, "会话目标…", () => EditThreadGoal(workspace, thread.ThreadId));
    }

    private async void EditThreadGoal(MainWindowViewModel workspace, string threadId)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        await PreviewDialog.EditThreadGoalAsync(owner, () => workspace.ReadThreadGoal(threadId),
            (revision, objective) => workspace.SetThreadGoal(threadId, revision, objective));
    }
}
