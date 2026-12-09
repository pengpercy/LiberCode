using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private void OpenSidebarTagFilter(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button button || Workspace is not { CanFilterSidebarTags: true } workspace) return;
        args.Handled = true;
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        var active = workspace.SidebarTagFilter;
        AddChoice(UiText.T("清除会话标签筛选"), null, active is null);
        var tags = workspace.ReadSidebarTagChoices();
        if (active is not null && !tags.Contains(active, StringComparer.Ordinal))
            tags = [active, ..tags]; // Keep the exact saved choice visible even with no current matches.
        if (tags.Count > 0) menu.Items.Add(new Separator());
        foreach (var tag in tags) AddChoice(tag, tag, tag == active);

        var hiddenChoices = tags.Concat(workspace.SidebarHiddenTags).Distinct(StringComparer.Ordinal).ToArray();
        if (hiddenChoices.Length > 0)
        {
            menu.Items.Add(new Separator());
            var hideMenu = new MenuItem { Header = UiText.T("隐藏带标签的会话") };
            foreach (var tag in hiddenChoices)
            {
                var isHidden = workspace.SidebarHiddenTags.Contains(tag, StringComparer.Ordinal);
                var item = new MenuItem { Header = tag, ToggleType = MenuItemToggleType.CheckBox, IsChecked = isHidden };
                item.Click += (_, _) =>
                {
                    if (ReferenceEquals(Workspace, workspace)) workspace.SetSidebarHiddenTag(tag, !isHidden);
                };
                hideMenu.Items.Add(item);
            }
            if (workspace.SidebarHiddenTags.Count > 0)
            {
                hideMenu.Items.Add(new Separator());
                var clear = new MenuItem { Header = UiText.T("取消隐藏所有标签") };
                clear.Click += (_, _) =>
                {
                    if (ReferenceEquals(Workspace, workspace)) workspace.ClearSidebarHiddenTags();
                };
                hideMenu.Items.Add(clear);
            }
            menu.Items.Add(hideMenu);
        }

        button.ContextMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(button.ContextMenu, menu)) button.ContextMenu = null;
        };
        menu.Open(button);

        void AddChoice(string label, string? tag, bool selected)
        {
            var item = new MenuItem { Header = label, ToggleType = MenuItemToggleType.Radio, IsChecked = selected };
            item.Click += (_, _) =>
            {
                if (ReferenceEquals(Workspace, workspace)) workspace.SetSidebarTagFilter(tag);
            };
            menu.Items.Add(item);
        }
    }

    private void AddThreadTagMenu(ContextMenu menu, MainWindowViewModel workspace, ThreadRecord thread)
    {
        if (!workspace.SupportsLocalThreadTags) return;
        Add(menu, "管理会话标签…", () => EditThreadTags(workspace, thread.ThreadId));
    }

    private async void EditThreadTags(MainWindowViewModel workspace, string threadId)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        await PreviewDialog.EditThreadTagsAsync(owner, () => workspace.ReadThreadTags(threadId),
            (tag, tagged) => workspace.SetThreadTag(threadId, tag, tagged));
    }
}
