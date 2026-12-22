using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Git;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ThreadDetails : UserControl
{
    private long _remoteEditorPathFlyoutVisit;
    private MainWindowViewModel.RemoteEditorAuthority? _remoteEditorPathOwner;
    private long _branchCreationFlyoutVisit;
    private sealed record DraftBranchFlyoutOwner(MainWindowViewModel Workspace, ProjectOption Project,
        WorktreeDraftOptions Options, ProjectSettingChoice? Mode, long DraftVisit, long FlyoutVisit,
        TopLevel? Window, Flyout Flyout);
    private DraftBranchFlyoutOwner? _draftBranchFlyoutOwner;

    public ThreadDetails()
    {
        InitializeComponent();
        InitializeSectionOrdering();
        if (RemoteEditorPathButton.Flyout is Flyout remotePathFlyout)
            remotePathFlyout.Opened += (_, _) =>
            {
                _remoteEditorPathFlyoutVisit++;
                var workspace = DataContext as MainWindowViewModel;
                if (remotePathFlyout.Content is StackPanel { Children: [TextBox path, ComboBox choices, Button, TextBlock feedback] })
                {
                    // The native flyout reuses its controls between visits. Keep
                    // unfinished input only for the exact same registered owner.
                    if (workspace?.OwnsRemoteFileEditor(_remoteEditorPathOwner) != true)
                    {
                        path.Text = "";
                        choices.SelectedIndex = 0;
                    }
                    feedback.IsVisible = false;
                }
                _remoteEditorPathOwner = workspace?.CaptureRemoteFileEditor();
            };
        if (EditorDropdownButton.Flyout is { } editorFlyout)
            editorFlyout.Opened += (_, _) =>
            {
                if (DataContext is MainWindowViewModel workspace)
                    _ = workspace.RefreshExternalEditorChoicesAsync();
            };
        if (BranchDropdownButton.Flyout is { } branchFlyout)
        {
            CancellationTokenSource? totals = null;
            branchFlyout.Closed += (_, _) =>
            {
                _branchCreationFlyoutVisit++;
                totals?.Cancel();
                if (DataContext is MainWindowViewModel workspace) workspace.DetailsRecordedBranchTotals = "";
            };
            branchFlyout.Opened += async (_, _) =>
            {
                var visit = ++_branchCreationFlyoutVisit;
                totals?.Cancel();
                if (DataContext is not MainWindowViewModel workspace) return;
                _draftBranchFlyoutOwner = workspace is { IsNamedProjectDraft: true, ActiveThread: null,
                    DraftProject: { } project, ComposerWorktreeOptions: { UsesWorktree: true } options } &&
                    branchFlyout is Flyout flyout
                    ? new(workspace, project, options, options.WorkspaceMode, workspace.ComposerDraftVisit,
                        visit, TopLevel.GetTopLevel(this), flyout)
                    : null;
                workspace.DetailsBranchSearch = "";
                using var load = new CancellationTokenSource();
                totals = load;
                try
                {
                    await workspace.LoadDetailsBranchPickerAsync(() => visit == _branchCreationFlyoutVisit &&
                        branchFlyout.IsOpen && IsEffectivelyVisible && ReferenceEquals(DataContext, workspace), load.Token);
                }
                finally { if (ReferenceEquals(totals, load)) totals = null; }
            };
        }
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
            workspace.SelectDetailsEditor(editor);
        EditorDropdownButton.Flyout?.Hide();
    }

    private async void OpenRemoteEditorPathClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button button || DataContext is not MainWindowViewModel workspace ||
            RemoteEditorPathButton.Flyout is not Flyout { IsOpen: true, Content: StackPanel panel } flyout ||
            panel.Children is not [TextBox path, ComboBox { SelectedItem: ComboBoxItem { Content: string editor } } choices,
                Button submit, TextBlock feedback] || !ReferenceEquals(button, submit) || !button.IsEnabled ||
            path.Text is not { Length: > 0 } requested) return;
        var visit = _remoteEditorPathFlyoutVisit;
        button.IsEnabled = path.IsEnabled = choices.IsEnabled = false;
        feedback.IsVisible = false;
        bool StillOwnsView() => visit == _remoteEditorPathFlyoutVisit && flyout.IsOpen && IsEffectivelyVisible && ReferenceEquals(DataContext, workspace) &&
            path.Text == requested && choices.SelectedItem is ComboBoxItem { Content: string current } && current == editor;
        try
        {
            var opened = await workspace.TryOpenBoundRemoteEditorPathAsync(_remoteEditorPathOwner, editor, requested, StillOwnsView);
            if (!StillOwnsView()) return;
            if (opened) flyout.Hide();
            else feedback.IsVisible = true;
        }
        finally { button.IsEnabled = path.IsEnabled = choices.IsEnabled = true; }
    }

    private async void SuggestFeatureBranchClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyEnabled: true, IsEffectivelyVisible: true } button ||
            DataContext is not MainWindowViewModel workspace ||
            BranchDropdownButton.Flyout is not Flyout { IsOpen: true } flyout) return;
        var visit = _branchCreationFlyoutVisit;
        button.IsEnabled = false;
        try
        {
            await workspace.SuggestDetailsFeatureBranchAsync(() => visit == _branchCreationFlyoutVisit &&
                flyout.IsOpen && IsEffectivelyVisible && ReferenceEquals(DataContext, workspace));
        }
        finally { button.IsEnabled = true; }
    }

    private async void CreateLocalBranchClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyEnabled: true, IsEffectivelyVisible: true } button ||
            DataContext is not MainWindowViewModel { DetailsNewBranchName: { } name } workspace ||
            BranchDropdownButton.Flyout is not Flyout { IsOpen: true } flyout) return;
        var visit = _branchCreationFlyoutVisit;
        button.IsEnabled = false;
        try
        {
            await workspace.CreateDetailsLocalBranchAsync(name, () => visit == _branchCreationFlyoutVisit &&
                flyout.IsOpen && IsEffectivelyVisible && ReferenceEquals(DataContext, workspace));
        }
        finally { button.IsEnabled = true; }
    }

    private async void RenameLocalBranchClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyEnabled: true, IsEffectivelyVisible: true } ||
            DataContext is not MainWindowViewModel { CanRenameDetailsLocalBranch: true } workspace ||
            BranchDropdownButton.Flyout is not Flyout { IsOpen: true } flyout ||
            PublicationOwner() is not { } owner || !BranchDropdownButton.IsEnabled) return;
        var target = workspace.DetailsBranchSearch;
        flyout.Hide();
        BranchDropdownButton.IsEnabled = false;
        try
        {
            await workspace.RenameDetailsLocalBranchAsync(target,
                (oldName, newName) => PreviewDialog.ConfirmAsync(owner,
                    MainWindowViewModel.GitPublicationText("重命名当前本地分支？", "Rename the current local branch?"),
                    MainWindowViewModel.GitPublicationText("重命名", "Rename"), $"{oldName} → {newName}", defaultAccept: false),
                () => owner.IsVisible && IsEffectivelyVisible && ReferenceEquals(DataContext, workspace) &&
                    ReferenceEquals(PublicationOwner(), owner));
        }
        finally { BranchDropdownButton.IsEnabled = true; }
    }

    private async void OpenWorktreeThreadClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyEnabled: true, IsEffectivelyVisible: true, DataContext: string branch } button ||
            DataContext is not MainWindowViewModel workspace ||
            BranchDropdownButton.Flyout is not Flyout { IsOpen: true } flyout) return;
        var visit = _branchCreationFlyoutVisit;
        button.IsEnabled = false;
        try
        {
            if (await workspace.OpenDetailsWorktreeThreadAsync(branch, () => visit == _branchCreationFlyoutVisit &&
                flyout.IsOpen && IsEffectivelyVisible && button.IsAttachedToVisualTree() && button.IsEffectivelyVisible &&
                button.DataContext is string current && current == branch &&
                ReferenceEquals(DataContext, workspace)) && visit == _branchCreationFlyoutVisit)
                flyout.Hide();
        }
        finally { button.IsEnabled = true; }
    }

    private void SelectBranchClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Content: string branch, IsEffectivelyEnabled: true } button ||
            DataContext is not MainWindowViewModel workspace || !workspace.DetailsLocalBranchCanSwitch(branch)) return;
        // Keep the captured draft even after Closed: a retired popup must never
        // let an old local choice fall back to checking out the next owner's branch.
        if (_draftBranchFlyoutOwner is { } owner &&
            (owner.FlyoutVisit != _branchCreationFlyoutVisit || !IsEffectivelyVisible ||
             owner.Window is null || !ReferenceEquals(owner.Window, TopLevel.GetTopLevel(this)) ||
             !ReferenceEquals(owner.Flyout, BranchDropdownButton.Flyout) ||
             owner.Flyout is not { IsOpen: true, Content: Control panel } ||
             !button.IsEffectivelyVisible || !button.IsAttachedToVisualTree() || !panel.IsVisualAncestorOf(button) ||
             !ReferenceEquals(TopLevel.GetTopLevel(panel), TopLevel.GetTopLevel(button)) ||
             !ReferenceEquals(owner.Workspace, workspace) || workspace.ComposerDraftVisit != owner.DraftVisit ||
             workspace.ActiveThread is not null || !workspace.IsNamedProjectDraft ||
             !ReferenceEquals(owner.Project, workspace.DraftProject) ||
             !ReferenceEquals(owner.Options, workspace.ComposerWorktreeOptions) || !owner.Options.UsesWorktree ||
             !ReferenceEquals(owner.Mode, owner.Options.WorkspaceMode))) return;
        workspace.SwitchDetailsBranchCommand.Execute(branch);
        BranchDropdownButton.Flyout?.Hide();
    }

    private void SelectRemoteBranchClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: GitRemoteBranchChoice remote } && DataContext is MainWindowViewModel workspace)
            workspace.SwitchDetailsRemoteBranchCommand.Execute(remote);
        BranchDropdownButton.Flyout?.Hide();
    }

    private async void RunGitCommitAndPushClick(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace || !workspace.DetailsCanInvokePrimaryPublication) return;
        if (workspace.DetailsOfferDraftPreview)
            await PreviewPullRequestDraftAsync(workspace, requireSyncedOffer: true);
        else if (workspace.DetailsOfferLocalCommit)
            await ReviewSelectedCommitAsync();
        else
            await PublishGitAsync(includeCommit: !workspace.DetailsOfferPushOnly, fromPrimary: true);
    }

    private async void RunSelectedCommitClick(object? sender, RoutedEventArgs args) =>
        await ReviewSelectedCommitAsync();

    private async Task ReviewSelectedCommitAsync()
    {
        if (DataContext is not MainWindowViewModel workspace || PublicationOwner() is not { } owner) return;
        GitActionsDropdownButton.Flyout?.Hide();
        await workspace.CreateDetailsSelectedCommitAsync((plan, retry) => PreviewDialog.ConfirmGitSelectedCommitAsync(owner, plan, retry),
            () => owner.IsVisible && ReferenceEquals(DataContext, workspace) && ReferenceEquals(PublicationOwner(), owner));
    }

    private async void RunInitialCommitClick(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace || PublicationOwner() is not { } owner) return;
        GitActionsDropdownButton.Flyout?.Hide();
        await workspace.CreateDetailsInitialCommitAsync(plan => PreviewDialog.ConfirmGitInitialCommitAsync(owner, plan),
            () => owner.IsVisible && ReferenceEquals(DataContext, workspace) && ReferenceEquals(PublicationOwner(), owner));
    }

    private async void RunGitPushClick(object? sender, RoutedEventArgs args)
    {
        GitActionsDropdownButton.Flyout?.Hide();
        await PublishGitAsync(includeCommit: false);
    }

    private async Task PublishGitAsync(bool includeCommit, bool fromPrimary = false)
    {
        if (DataContext is not MainWindowViewModel workspace || workspace.DetailsBranchBehindUpstream ||
            !includeCommit && !workspace.DetailsCanPush || PublicationOwner() is not { } owner) return;
        var reviewOpened = false;
        await workspace.PublishDetailsAsync(includeCommit, plan =>
            {
                reviewOpened = true;
                return PreviewDialog.ConfirmGitPublicationAsync(owner, plan);
            },
            () => owner.IsVisible && (reviewOpened || ReferenceEquals(DataContext, workspace) &&
                ReferenceEquals(PublicationOwner(), owner) && IsEffectivelyVisible), fromPrimary);
    }

    private async void RunGitResumeClick(object? sender, RoutedEventArgs args) => await ContinueGitPublicationAsync(false);
    private async void RunGitPullRequestDraftPreviewClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { IsEnabled: true } && DataContext is MainWindowViewModel workspace)
            await PreviewPullRequestDraftAsync(workspace, requireSyncedOffer: false);
    }

    private bool _previewingDraft;
    private async Task PreviewPullRequestDraftAsync(MainWindowViewModel workspace, bool requireSyncedOffer)
    {
        if (_previewingDraft || PublicationOwner() is not { } owner) return;
        GitActionsDropdownButton.Flyout?.Hide();
        _previewingDraft = true;
        try
        {
            bool ViewMatches() => owner.IsVisible && ReferenceEquals(PublicationOwner(), owner) &&
                ReferenceEquals(DataContext, workspace) && IsEffectivelyVisible;
            var draft = await workspace.ReadDetailsPullRequestDraftPreviewAsync(ViewMatches, requireSyncedOffer);
            if (draft is not null && ViewMatches()) await PreviewDialog.ShowLocalPullRequestDraftAsync(owner, draft);
        }
        finally { _previewingDraft = false; }
    }

    private async void RunGitPullRequestClick(object? sender, RoutedEventArgs args) => await ContinueGitPublicationAsync(true);

    private async Task ContinueGitPublicationAsync(bool pullRequest)
    {
        GitActionsDropdownButton.Flyout?.Hide();
        if (DataContext is not MainWindowViewModel workspace || PublicationOwner() is not { } owner) return;
        var reviewOpened = false;
        await workspace.ContinueDetailsPublicationAsync(pullRequest,
            receipt =>
            {
                reviewOpened = true;
                return PreviewDialog.ConfirmGitResumeAsync(owner, receipt);
            },
            review =>
            {
                reviewOpened = true;
                return PreviewDialog.ConfirmGitPullRequestAsync(owner, review);
            },
            () => owner.IsVisible && (reviewOpened || ReferenceEquals(DataContext, workspace) &&
                ReferenceEquals(PublicationOwner(), owner) && IsEffectivelyVisible));
    }

    private Window? PublicationOwner()
    {
        var root = TopLevel.GetTopLevel(this);
        return root as Window ?? (this.FindLogicalAncestorOfType<Popup>()?.PlacementTarget is { } anchor
            ? TopLevel.GetTopLevel(anchor) as Window
            : null);
    }

    private void RunGitFetchTrackingClick(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace)
            workspace.GitFetchTrackingDetailsCommand.Execute(null);
        GitActionsDropdownButton.Flyout?.Hide();
    }

    private void RunGitPullClick(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace)
            workspace.GitPullDetailsCommand.Execute(null);
        GitActionsDropdownButton.Flyout?.Hide();
    }

    private async void OpenAgentRun(object? sender, RoutedEventArgs args)
    {
        if (sender is not AgentRunButton { DataContext: AgentRunRow row } button ||
            DataContext is not MainWindowViewModel workspace) return;

        if (button.CurrentClickIntent == AgentRunButton.ClickIntent.Cancelled) return;
        if (button.CurrentClickIntent == AgentRunButton.ClickIntent.MainPane &&
            row.Task is { IsNative: false, IsActive: false })
        {
            await workspace.OpenHistoricalChildInMainAsync(row);
            return;
        }
        workspace.OpenAgentRun(row, inMainPane: false);
    }

    private async void OpenAgentRunInMain(object? sender, RoutedEventArgs args)
    {
        if (sender is AgentRunButton { DataContext: AgentRunRow { Task: { IsNative: false, IsActive: false } } row }
            && DataContext is MainWindowViewModel
                { IsOverlayOpen: false, IsSettingsOpen: false, IsModelPickerOpen: false } workspace)
            await workspace.OpenHistoricalChildInMainAsync(row);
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
