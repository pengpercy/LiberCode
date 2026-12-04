using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private void AddThreadTagMenu(ContextMenu menu, MainWindowViewModel workspace, ThreadRecord thread)
    {
        if (workspace.SupportsLocalThreadTags)
            Add(menu, "管理会话标签…", () => EditThreadTags(workspace, thread.ThreadId));
    }

    private async void EditThreadTags(MainWindowViewModel workspace, string threadId)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        await PreviewDialog.EditThreadTagsAsync(owner, () => workspace.ReadThreadTags(threadId),
            (tag, tagged) => workspace.SetThreadTag(threadId, tag, tagged));
    }
}
