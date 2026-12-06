using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ThreadDetails : UserControl
{
    public ThreadDetails()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            if (DataContext is MainWindowViewModel workspace)
                workspace.RefreshThreadDetails();
        };
    }

    private void AttachAgentHoverCard(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button button || ToolTip.GetTip(button) is not null) return;
        var content = new ContentControl { ContentTemplate = (IDataTemplate)Resources["AgentHoverTemplate"]! };
        ThreadHoverCard.Attach(button, content, 300, PlacementMode.LeftEdgeAlignedTop);
        ToolTip.AddToolTipOpeningHandler(button, (_, _) =>
        {
            if (button.DataContext is AgentRunRow row && DataContext is MainWindowViewModel workspace)
                content.Content = workspace.DescribeAgent(row);
        });
    }

    private void SelectEditor(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Content: string editor } && DataContext is MainWindowViewModel workspace)
            workspace.DetailsEditor = editor;
        EditorDropdownButton.Flyout?.Hide();
    }

    private void SelectBranchClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Content: string branch } && DataContext is MainWindowViewModel workspace)
            workspace.SwitchDetailsBranchCommand.Execute(branch);
        BranchDropdownButton.Flyout?.Hide();
    }

    private void RunGitPushClick(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace)
            workspace.GitPushDetailsCommand.Execute(null);
        GitActionsDropdownButton.Flyout?.Hide();
    }

    private void RunGitPullClick(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace)
            workspace.GitPullDetailsCommand.Execute(null);
        GitActionsDropdownButton.Flyout?.Hide();
    }

    private void OpenAgentRun(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: AgentRunRow row } && DataContext is MainWindowViewModel workspace)
            workspace.OpenAgentRun(row, inMainPane: false);
    }

    private void AgentRunMenu(object? sender, ContextRequestedEventArgs args)
    {
        if (sender is not Button { DataContext: AgentRunRow row } button || DataContext is not MainWindowViewModel workspace)
            return;
        ToolTip.SetIsOpen(button, false);
        var side = new MenuItem { Header = UiText.T("在侧聊中打开") };
        side.Click += (_, _) => workspace.OpenAgentRun(row, false);
        var menu = new ContextMenu { Items = { side } };
        if (!row.Task.IsNative)
        {
            var main = new MenuItem { Header = UiText.T("在主会话区打开") };
            main.Click += (_, _) => workspace.OpenAgentRun(row, true);
            menu.Items.Add(main);
        }
        menu.Open(button);
        args.Handled = true;
    }

    private void ShowMoreActiveAgents(object? sender, RoutedEventArgs args) => ShowMoreAgents(previous: false, ActiveAgentList);

    private void ShowMorePreviousAgents(object? sender, RoutedEventArgs args) => ShowMoreAgents(previous: true, PreviousAgentList);

    private void ShowMoreAgents(bool previous, ScrollViewer list)
    {
        if (DataContext is not MainWindowViewModel workspace) return;
        workspace.ShowMoreAgents(previous);
        // The reveal button disappears on the final page. Keep keyboard focus in the list.
        if (previous ? !workspace.CanShowMorePreviousAgents : !workspace.CanShowMoreActiveAgents)
            list.Focus(NavigationMethod.Tab);
    }
}
