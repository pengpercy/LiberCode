using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private async void StartScratch(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel { CanStartScratch: true } workspace ||
            !await workspace.OpenConversationStartForAsync(null)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(DataContext, workspace) && workspace.IsScratchDraft &&
                !workspace.IsOverlayOpen && ScratchProjectTrigger.IsEffectivelyVisible)
                ScratchProjectTrigger.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void OpenDraftProjectPicker(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button trigger || DataContext is not MainWindowViewModel { IsProjectDraftOpen: true } workspace)
            return;
        var source = workspace.DraftProject;
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        bool Current() => ReferenceEquals(DataContext, workspace) && workspace.IsProjectDraftOpen &&
            ReferenceEquals(source, workspace.DraftProject) && !workspace.IsOverlayOpen;
        foreach (var project in workspace.NewThreadProjectOptions.Where(item => !item.IsRemote && !item.IsArchived)
            .OrderByDescending(item => ReferenceEquals(item, source)))
        {
            var item = new MenuItem { Header = project.Name, DataContext = project, IsEnabled = project != source };
            ToolTip.SetTip(item, project.Location);
            item.Click += async (_, _) =>
            {
                if (!Current() || !workspace.CanOpenPaletteDraft(project)) return;
                menu.Close();
                if (await workspace.OpenConversationStartForAsync(project) && ReferenceEquals(DataContext, workspace) &&
                    workspace.IsProjectDraftOpen && workspace.DraftProject == project)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ReferenceEquals(DataContext, workspace) && workspace.IsProjectDraftOpen &&
                            workspace.DraftProject == project && !workspace.IsOverlayOpen) TryFocusEditorPreservingSelection();
                    }, DispatcherPriority.Loaded);
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var add = new MenuItem { Header = UiText.T("添加项目") };
        add.Click += (_, _) => { if (Current()) workspace.OpenAddProjectCommand.Execute(null); };
        menu.Items.Add(add);
        if (workspace.IsNamedProjectDraft)
        {
            var advanced = new MenuItem { Header = UiText.T("更多新建选项…") };
            advanced.Click += (_, _) => { if (Current()) workspace.OpenNewThreadCommand.Execute(null); };
            menu.Items.Add(advanced);
        }
        trigger.ContextMenu = menu;
        menu.Open(trigger);
    }

    private void OpenDraftPermissions(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel { IsProjectDraftOpen: true } workspace) return;
        workspace.IsModelPickerOpen = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(DataContext, workspace) && workspace.IsProjectDraftOpen && workspace.IsModelPickerOpen)
                ModelPicker.OpenPermissions();
        }, DispatcherPriority.Loaded);
    }

    private void OpenDraftBranchDetails(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window && sender is Button button)
            window.ToggleDetails(button, args);
    }
}
