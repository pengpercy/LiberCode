using System.Globalization;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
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
        var search = new TextBox
        {
            Name = "DraftProjectSearchInput", Classes = { "compact" },
            PlaceholderText = UiText.T("搜索已登记项目…"),
        };
        AutomationProperties.SetName(search, search.PlaceholderText);
        var empty = new TextBlock
        {
            Name = "DraftProjectSearchEmpty", IsVisible = false, IsHitTestVisible = false,
            Classes = { "muted" }, Text = UiText.T("没有匹配的项目"),
            Margin = new Thickness(4, 2, 4, 4),
        };
        var menu = new ContextMenu
        {
            Placement = PlacementMode.Bottom, Classes = { "draftProjectPicker" }, MinWidth = 220,
            Tag = new StackPanel { Spacing = 4, Children = { search, empty } },
        };
        var rows = new Dictionary<ProjectOption, MenuItem>();
        var nameObservers = new Dictionary<ProjectOption, PropertyChangedEventHandler>();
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
            ReferenceEquals(source, workspace.DraftProject) && workspace.ComposerDraftVisit == sourceVisit &&
            !workspace.IsOverlayOpen;

        string Query() => search.Text?.Trim() ?? "";
        bool Matches(ProjectOption project)
        {
            var query = Query();
            if (query.Length == 0) return true;
            // Only display labels participate in accent-insensitive search. The
            // menu item and its exact registered project remain the selection.
            var comparison = CultureInfo.InvariantCulture.CompareInfo;
            const CompareOptions fold = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            return comparison.Compare(query, "", fold) != 0 &&
                comparison.IndexOf(project.Name, query, fold) >= 0;
        }
        void RefreshFilter()
        {
            var shown = false;
            foreach (var (project, row) in rows)
            {
                row.IsVisible = Matches(project);
                shown |= row.IsVisible;
            }
            divider.IsVisible = shown;
            empty.IsVisible = !shown && Query().Length != 0;
        }

        void WatchProjectName(ProjectOption project, MenuItem item)
        {
            if (!watching || nameObservers.ContainsKey(project)) return;
            var visit = generation;
            void RefreshName()
            {
                if (visit != generation || !watching || !menu.IsOpen ||
                    !ReferenceEquals(rows.GetValueOrDefault(project), item) || !catalog.Contains(project)) return;
                if (!Current())
                {
                    menu.Close();
                    return;
                }
                if (item.Header is string displayed && string.Equals(displayed, project.Name, StringComparison.Ordinal))
                    return;
                // Retain this native row and its exact registration. The label
                // and its current query membership must change together.
                item.Header = project.Name;
                RefreshFilter();
            }

            PropertyChangedEventHandler changed = (_, args) =>
            {
                if (args.PropertyName != nameof(ProjectOption.Name)) return;
                if (Dispatcher.UIThread.CheckAccess()) RefreshName();
                else Dispatcher.UIThread.Post(RefreshName, DispatcherPriority.Background);
            };
            nameObservers.Add(project, changed);
            project.PropertyChanged += changed;
            RefreshName();
        }

        void StopWatchingProjectName(ProjectOption project)
        {
            if (nameObservers.Remove(project, out var changed))
                project.PropertyChanged -= changed;
        }

        async Task SelectProjectAsync(ProjectOption project, MenuItem item)
        {
            if (selecting || !menu.IsOpen || !Current() || rows.GetValueOrDefault(project) != item ||
                !item.IsVisible || !Matches(project) || !workspace.CanOpenPaletteDraft(project)) return;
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
        }

        search.TextChanged += (_, _) => { if (menu.IsOpen && Current()) RefreshFilter(); };
        search.AddHandler(KeyDownEvent, async (_, key) =>
        {
            if (!menu.IsOpen || !Current() || !search.IsFocused || key.KeyModifiers != KeyModifiers.None ||
                search.GetVisualDescendants().OfType<TextPresenter>().Any(text => text.PreeditText is { Length: > 0 })) return;
            if (key.Key == Key.Escape)
            {
                key.Handled = true;
                menu.Close();
                if (Current()) trigger.Focus();
            }
            else if (key.Key is Key.Enter or Key.Down)
            {
                key.Handled = true;
                var eligible = menu.Items.OfType<MenuItem>().Where(item =>
                    item.IsEffectivelyVisible && item.IsEffectivelyEnabled &&
                    item.DataContext is ProjectOption project && Matches(project) &&
                    ReferenceEquals(rows.GetValueOrDefault(project), item))
                    .Take(2).ToArray();
                if (key.Key == Key.Enter && Query().Length > 0 && eligible.Length == 1 &&
                    eligible[0].DataContext is ProjectOption selection)
                    await SelectProjectAsync(selection, eligible[0]);
                else if (key.Key == Key.Down && eligible.Length != 0)
                    eligible[0].Focus();
            }
        }, RoutingStrategies.Tunnel);

        void ReconcileRows()
        {
            var choices = catalog.Where(item => !item.IsRemote && !item.IsArchived)
                .OrderByDescending(item => ReferenceEquals(item, source)).ToArray();
            var live = choices.ToHashSet();
            foreach (var (project, item) in rows.ToArray())
            {
                if (live.Contains(project)) continue;
                StopWatchingProjectName(project);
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
                item.Click += async (_, _) => await SelectProjectAsync(project, item);
                rows.Add(project, item);
                menu.Items.Insert(insert++, item);
                WatchProjectName(project, item);
            }
            RefreshFilter();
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
            foreach (var (project, item) in rows)
            {
                StopWatchingProjectName(project);
                menu.Items.Remove(item);
            }
            rows.Clear();
            ReconcileRows();
        }

        void WatchMenu()
        {
            if (watching || !menu.IsOpen || !Current()) return;
            watching = true;
            catalog.CollectionChanged += CatalogChanged;
            WatchOwner();
            foreach (var (project, item) in rows) WatchProjectName(project, item);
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
            foreach (var project in nameObservers.Keys.ToArray()) StopWatchingProjectName(project);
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
                focused is not MenuItem && !ReferenceEquals(focused, search) &&
                !ReferenceEquals(focused, menu) && !menu.IsVisualAncestorOf(focused) &&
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
            if (source is not null && workspace.HasRecoverableSidebarGroupDrafts(source))
            {
                var recover = new MenuItem { Name = "RecoverDraftProjectGroupedDrafts", Header = UiText.T("恢复分组草稿…") };
                recover.Click += async (_, _) =>
                {
                    if (!Current() || workspace.ComposerDraftVisit != sourceVisit ||
                        TopLevel.GetTopLevel(this) is not Window { IsVisible: true } owner) return;
                    await LiberCode.Controls.PreviewDialog.RecoverSidebarGroupDraftsAsync(owner, source.Name,
                        workspace.ReadRecoverableSidebarGroupDrafts(source));
                };
                menu.Items.Add(recover);
            }
        }
        menu.Opening += (_, opening) =>
        {
            if (!Current()) { opening.Cancel = true; return; }
            search.Text = "";
            PrepareRows();
        };
        menu.Opened += (_, _) =>
        {
            WatchMenu();
            var visit = generation;
            Dispatcher.UIThread.Post(() =>
            {
                if (generation == visit && menu.IsOpen && Current() && search.IsEffectivelyVisible)
                    search.Focus();
            }, DispatcherPriority.Loaded);
        };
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
