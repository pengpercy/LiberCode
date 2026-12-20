using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
        var sourceVisit = workspace.ComposerDraftVisit;
        var catalog = workspace.NewThreadProjectOptions;
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        var rows = new Dictionary<ProjectOption, MenuItem>();
        var divider = new Separator();
        var generation = 0L;
        var refreshPending = false;
        var watching = false;
        var watchingOwner = false;
        var selecting = false;
        var retired = false;
        bool Current() => !retired && trigger.IsAttachedToVisualTree() &&
            ReferenceEquals(trigger.ContextMenu, menu) && trigger.IsEffectivelyVisible &&
            ReferenceEquals(DataContext, workspace) && workspace.IsProjectDraftOpen &&
            ReferenceEquals(source, workspace.DraftProject) && !workspace.IsOverlayOpen;

        void ReconcileRows()
        {
            var choices = catalog.Where(item => !item.IsRemote && !item.IsArchived)
                .OrderByDescending(item => ReferenceEquals(item, source)).ToArray();
            var live = choices.ToHashSet();
            foreach (var (project, item) in rows.ToArray())
            {
                if (live.Contains(project)) continue;
                rows.Remove(project);
                menu.Items.Remove(item);
            }
            // Keep the opening relative order of live rows and leave their native
            // MenuItems mounted. Only newly eligible project objects are added.
            var insert = menu.Items.IndexOf(divider);
            foreach (var project in choices)
            {
                if (rows.ContainsKey(project)) continue;
                var item = new MenuItem { Header = project.Name, DataContext = project, IsEnabled = project != source };
                ToolTip.SetTip(item, project.Location);
                item.Click += async (_, _) =>
                {
                    if (selecting || !menu.IsOpen || !Current() || rows.GetValueOrDefault(project) != item ||
                        !workspace.CanOpenPaletteDraft(project)) return;
                    selecting = true;
                    WatchOwner();
                    try
                    {
                        menu.Close();
                        if (await workspace.OpenConversationStartForAsync(project,
                            stillAllowed: () => Current() && workspace.CanOpenPaletteDraft(project)) &&
                            ReferenceEquals(DataContext, workspace) &&
                            workspace.IsProjectDraftOpen && workspace.DraftProject == project)
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (ReferenceEquals(DataContext, workspace) && workspace.IsProjectDraftOpen &&
                                    workspace.DraftProject == project && !workspace.IsOverlayOpen) TryFocusEditorPreservingSelection();
                            }, DispatcherPriority.Loaded);
                    }
                    finally
                    {
                        selecting = false;
                        if (!watching) StopWatchingOwner();
                    }
                };
                rows.Add(project, item);
                menu.Items.Insert(insert++, item);
            }
            divider.IsVisible = rows.Count > 0;
        }

        void CatalogChanged(object? owner, NotifyCollectionChangedEventArgs change)
        {
            if (refreshPending) return;
            refreshPending = true;
            var visit = generation;
            Dispatcher.UIThread.Post(() =>
            {
                if (generation != visit) return;
                refreshPending = false;
                if (!menu.IsOpen) return;
                if (Current()) ReconcileRows();
                else menu.Close();
            }, DispatcherPriority.Background);
        }

        void Detached(object? owner, VisualTreeAttachmentEventArgs change) => RetireMenu();
        void ContextChanged(object? owner, EventArgs change) => RetireMenu();
        void RetireMenu()
        {
            retired = true;
            StopWatching();
            StopWatchingOwner();
            menu.Close();
        }

        void PrepareRows()
        {
            foreach (var item in rows.Values) menu.Items.Remove(item);
            rows.Clear();
            ReconcileRows();
        }

        void WatchMenu()
        {
            if (watching || !menu.IsOpen || !Current()) return;
            watching = true;
            catalog.CollectionChanged += CatalogChanged;
            WatchOwner();
        }

        void WatchOwner()
        {
            if (watchingOwner) return;
            watchingOwner = true;
            trigger.DetachedFromVisualTree += Detached;
            DataContextChanged += ContextChanged;
        }

        void StopWatchingOwner()
        {
            if (!watchingOwner) return;
            watchingOwner = false;
            trigger.DetachedFromVisualTree -= Detached;
            DataContextChanged -= ContextChanged;
        }

        void StopWatching()
        {
            if (!watching) return;
            watching = false;
            ++generation;
            refreshPending = false;
            catalog.CollectionChanged -= CatalogChanged;
            // Normal close ends list updates, but a pending selection must still
            // observe source detachment or replacement until its flush commits.
            if (!selecting) StopWatchingOwner();
        }
        menu.Items.Add(divider);
        var add = new MenuItem { Header = UiText.T("添加项目") };
        add.Click += (_, _) =>
        {
            if (selecting || !menu.IsOpen || !Current() || workspace.ComposerDraftVisit != sourceVisit ||
                TopLevel.GetTopLevel(this) is not Window owner) return;

            // Keep V2's detach/DataContext observer through synchronous handoff.
            selecting = true;
            WatchOwner();
            try
            {
                // WorkspaceFlyout samples the invoking focus synchronously when it opens.
                // The popup's focused MenuItem cannot be restored after that popup retires.
                menu.Close();
                if (!OwnsInvocation()) return;
                if (!HasReturnAnchor())
                {
                    // Prefer the exact initiating control. Focusing the editor as a
                    // fallback must not alter its text, caret, or selection.
                    if (!trigger.Focus() && OwnsInvocation())
                        TryFocusEditorPreservingSelection();
                }
                if (OwnsInvocation() && HasReturnAnchor())
                    workspace.OpenAddProjectCommand.Execute(null);
            }
            finally
            {
                selecting = false;
                if (!watching) StopWatchingOwner();
            }

            bool HasReturnAnchor() => owner.FocusManager?.GetFocusedElement() is Control
                { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true } focused &&
                focused is not MenuItem && !ReferenceEquals(focused, menu) && !menu.IsVisualAncestorOf(focused) &&
                focused.IsAttachedToVisualTree() && ReferenceEquals(TopLevel.GetTopLevel(focused), owner);

            bool OwnsInvocation() => Current() && workspace.ComposerDraftVisit == sourceVisit &&
                !menu.IsOpen && owner.IsActive && owner.IsVisible && this.IsAttachedToVisualTree() &&
                trigger.IsEffectivelyEnabled && ReferenceEquals(TopLevel.GetTopLevel(trigger), owner) &&
                ReferenceEquals(TopLevel.GetTopLevel(this), owner);
        };
        menu.Items.Add(add);
        if (workspace.IsNamedProjectDraft)
        {
            var advanced = new MenuItem { Header = UiText.T("更多新建选项…") };
            advanced.Click += (_, _) => { if (Current()) workspace.OpenNewThreadCommand.Execute(null); };
            menu.Items.Add(advanced);
        }
        menu.Opening += (_, opening) =>
        {
            if (!Current()) { opening.Cancel = true; return; }
            PrepareRows();
        };
        menu.Opened += (_, _) => WatchMenu();
        menu.Closed += (_, _) => StopWatching();
        trigger.ContextMenu = menu;
        PrepareRows();
        menu.Open(trigger);
        WatchMenu();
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
