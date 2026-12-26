using System.Globalization;
using System.Text;
using Avalonia.Media.TextFormatting.Unicode;
using System.ComponentModel;
using Avalonia;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LiberCode.Controls;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;

namespace LiberCode.Views;

public partial class RightPanelTabs : UserControl
{
    private async void CopyInspectorXlsxCell(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } button ||
            !ReferenceEquals(button, InspectorXlsxCopyCell) || _workspace is not { } owner ||
            !owner.IsInspectorXlsxGridVisible || !InspectorXlsxGrid.CanCopyCell ||
            !InspectorXlsxGrid.OwnsSelection(owner.InspectorXlsxGridSheet) ||
            TopLevel.GetTopLevel(button)?.Clipboard is not { } clipboard) return;
        var text = InspectorXlsxGrid.SelectedValue;
        try { await clipboard.SetTextAsync(text); }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or IOException) { }
    }

    private void KeepDiffSelection(object? sender, FocusChangingEventArgs args)
    {
        // Pointer refresh and inline expansion need not steal the user's native selection.
        // Keyboard navigation is unaffected; disappearing lines release focus naturally.
        if (args.NavigationMethod == NavigationMethod.Pointer && ReferenceEquals(sender, args.NewFocusedElement) &&
            args.OldFocusedElement is SelectableTextBlock { CanCopy: true, DataContext: DiffLine } text &&
            InspectorDiffScroll.IsVisualAncestorOf(text))
            args.TryCancel();
    }

    private async void ExpandDiffContextClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: DiffContextOffer offer, IsEffectivelyEnabled: true } button ||
            _workspace is not { } owner || button.GetVisualAncestors().OfType<StackPanel>()
                .FirstOrDefault(parent => parent.Name == "DiffChangeFileRow")?.DataContext is not DiffFileGroupViewModel file)
            return;

        bool Mounted() => ReferenceEquals(owner, _workspace) && button.IsEffectivelyVisible &&
            ReferenceEquals(button.DataContext, offer) && this.IsVisualAncestorOf(button) &&
            TopLevel.GetTopLevel(button) is Window;
        if (!Mounted() || file.IsReadingFullVersions) return;
        args.Handled = true;
        button.IsEnabled = false;
        try { await owner.ExpandDiffContextAsync(file, offer, Mounted); }
        finally { button.IsEnabled = true; }
    }

    private MainWindowViewModel? _workspace;
    private bool _fileTreeSearchEscapeHeld;
    private (ToggleButton Toggle, StackPanel Host, MarkdownBody Body)? _gitLabDescription;
    private PointerPressedEventArgs? _tabPress;
    private Point _tabPressPoint;
    private InspectorTab? _draggingTab;
    private static readonly DataFormat<string> PanelDrag = DataFormat.CreateStringApplicationFormat("libercode-panel-id");

    public RightPanelTabs()
    {
        InitializeComponent();
        PrSummaryFootnoteBody.AttachedToVisualTree += (_, _) => QueuePrSummaryFootnoteScope();
        PrSummaryFootnoteBody.DetachedFromVisualTree += (_, _) => RetirePrSummaryFootnoteScope();
        WireDiffBasePicker();
        WireDiffReadingInput();
        WireDiffBodyPresentation();
        WireDiffWrap();
        WireDiffCurrentFileContext();
        WireDiffSyntax();
        WireInspectorSourceViewport();
        WireInspectorRasterZoom();
        WireInspectorStyledReadingSize();
        WireReadOnlyMarkdown();
        WireFileTreePathHints();
        WireInspectorFileTabReorder();
        InspectorXlsxGrid.AddHandler(KeyDownEvent, CopyInspectorXlsxRangeKey, RoutingStrategies.Tunnel);
        FilesContentSearchField.AddHandler(KeyDownEvent, RouteProjectContentSearchKey, RoutingStrategies.Tunnel);
        FilesContentSearchField.LostFocus += (_, _) => ClearProjectContentKeyboardSelection();
        FilesContentSearchRows.DetachedFromVisualTree += (_, _) => ClearProjectContentKeyboardSelection();
        FileTreeSearchField.AddHandler(KeyDownEvent, RouteFilenameSearchNavigation, RoutingStrategies.Tunnel);
        FileTreeSearchField.LostFocus += (_, _) => _fileTreeSearchEscapeHeld = false;
        FileTreeSearchField.AddHandler(KeyUpEvent, (_, args) =>
        {
            if (args.Key == Key.Escape) _fileTreeSearchEscapeHeld = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AttachedToVisualTree += (_, _) =>
        {
            _workspace?.SetFileTreeDirectoryLoadSurface(this, attached: true);
            RefreshMarkdownHeadingNavigation();
            QueuePrSummaryFootnoteScope();
            StartInspectorRasterVisibilityWatch();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            StopInspectorRasterVisibilityWatch();
            RetireInspectorRasterZoom();
            InspectorRasterZoomToolbar.IsVisible = false;
            RetirePrSummaryFootnoteScope();
            RetireMarkdownHeadingNavigation();
            RetireFileTreeCopyPath();
            RetireInspectorFileTabCopyPath();
            RetireInspectorFileTabCloseOthers();
            RetireDiffJumpOpening();
            RetireIssueCommentIntent();
            CloseFileTreePathHint();
            _workspace?.SetFileTreeDirectoryLoadSurface(this, attached: false);
            ClearGitLabDescription();
            CloseSideModelFlyout();
        };
        SideChat.AddHandler(PointerPressedEvent, FindTextBlock.DismissSelectionOnBackgroundPress, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            StopInspectorRasterVisibilityWatch();
            RetireInspectorRasterZoom();
            RetirePrSummaryFootnoteScope();
            ClearProjectContentKeyboardSelection();
            RetireFileTreeCopyPath();
            RetireInspectorFileTabCopyPath();
            RetireInspectorFileTabCloseOthers();
            RetireDiffJumpOpening();
            RetireIssueCommentIntent();
            CloseFileTreePathHint();
            CloseSideModelFlyout();
            ClearGitLabDescription();
            CancelInspectorTerminalFocus();
            if (_workspace is not null)
            {
                _workspace.SetFileTreeDirectoryLoadSurface(this, attached: false);
                if (DiffCompareTargetButton.Flyout is { IsOpen: true } current) current.Hide();
                _workspace.PropertyChanged -= WorkspaceChanged;
                _workspace.InspectorSecondaryFocusRequested -= RequestRetainedInspectorSplitFocus;
            }
            _workspace = DataContext as MainWindowViewModel;
            if (this.IsAttachedToVisualTree()) _workspace?.SetFileTreeDirectoryLoadSurface(this, attached: true);
            RefreshInspectorMarkdown(reset: true);
            ResetInspectorSourceViewport();
            ResetInspectorEditorFind();
            if (_workspace is not null)
            {
                _workspace.PropertyChanged += WorkspaceChanged;
                _workspace.InspectorSecondaryFocusRequested += RequestRetainedInspectorSplitFocus;
            }
            QueuePrSummaryFootnoteScope();
            StartInspectorRasterVisibilityWatch();
        };
        WirePrActivityDisclosureInput();
        WirePullRequestSavedViews();
        WireRenderedMarkdownFind();
    }

    private void WireDiffBasePicker()
    {
        if (DiffCompareTargetButton.Flyout is not Flyout { Content: StackPanel panel } flyout ||
            panel.Children.OfType<TextBox>().SingleOrDefault() is not { } search ||
            panel.Children.OfType<TextBlock>().SingleOrDefault() is not { } status ||
            panel.Children.OfType<ScrollViewer>().SingleOrDefault()?.Content is not ItemsControl choices) return;

        var opening = 0;
        var ready = false;
        void RefreshChoices()
        {
            if (!ready) return;
            var query = search.Text?.Trim() ?? "";
            var matches = _workspace is { } owner ? owner.DiffBaseReferences.Where(item =>
                (query.Length == 0 || !owner.IsAutomaticDiffBaseChoice(item)) &&
                item.Label.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(100).ToArray() : [];
            choices.ItemsSource = matches;
            status.IsVisible = matches.Length == 0;
            if (matches.Length == 0) status.Text = UiText.T("没有匹配的 Git 引用。");
        }

        flyout.Opened += async (_, _) =>
        {
            var current = ++opening;
            ready = false;
            choices.ItemsSource = Array.Empty<GitDiffBaseReference>();
            status.Text = UiText.T("正在读取 Git 引用…");
            status.IsVisible = true;
            search.Text = "";
            search.Focus();
            if (_workspace is not { } workspace) return;
            var loaded = await workspace.OpenDiffBasePickerAsync();
            if (current != opening || !ReferenceEquals(_workspace, workspace)) return;
            if (!loaded)
            {
                status.Text = UiText.T("无法读取 Git 引用。");
                return;
            }
            ready = true;
            RefreshChoices();
        };
        flyout.Closed += (_, _) =>
        {
            ++opening;
            ready = false;
            choices.ItemsSource = Array.Empty<GitDiffBaseReference>();
            status.IsVisible = false;
            _workspace?.InvalidateDiffBasePicker();
        };
        search.TextChanged += (_, _) => RefreshChoices();
        search.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter || args.KeyModifiers != KeyModifiers.None ||
                choices.Items.Cast<GitDiffBaseReference>().FirstOrDefault() is not { } choice) return;
            if (_workspace?.SelectDiffBase(choice) == true)
            {
                args.Handled = true;
                flyout.Hide();
            }
        };
    }

    private void SelectDiffBaseClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: GitDiffBaseReference choice } && _workspace?.SelectDiffBase(choice) == true)
            DiffCompareTargetButton.Flyout?.Hide();
    }

    internal TextBox? FocusedSideReply => SideReplyInput.IsKeyboardFocusWithin ? SideReplyInput : null;

    // The shared inspector header, other tabs and the composer are not Preview input.
    internal TextBox? PreviewShortcutAddress =>
        InspectorPreviewSurface.IsKeyboardFocusWithin && InspectorPreviewAddress.IsEffectivelyVisible &&
        InspectorPreviewAddress.IsEffectivelyEnabled ? InspectorPreviewAddress : null;

    private void SelectInspectorEpubChapter(object? sender, SelectionChangedEventArgs args)
    {
        if (_workspace is not { } workspace || sender is not ComboBox combo ||
            combo.SelectedItem is not MainWindowViewModel.InspectorEpubChoice choice) return;
        var file = workspace.ActiveInspectorFile;
        var visit = workspace.ComposerDraftVisit;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_workspace, workspace) && ReferenceEquals(workspace.ActiveInspectorFile, file) &&
                workspace.ComposerDraftVisit == visit &&
                ReferenceEquals(workspace.SelectedInspectorEpubChapter, choice) && combo.IsEffectivelyVisible)
                InspectorFileViewport.ScrollToHome();
        }, DispatcherPriority.Loaded);
    }

    internal bool TryFocusFileTreeSearch()
    {
        if (_workspace is not { IsRightPanelOpen: true, IsFilesTab: true } workspace ||
            !ReferenceEquals(DataContext, workspace)) return false;
        var search = workspace.IsFileContentSearchMode ? FilesContentSearchField : FileTreeSearchField;
        return search.IsEffectivelyVisible && search.IsEffectivelyEnabled && search.Focus();
    }

    private void RouteFilenameSearchNavigation(object? sender, KeyEventArgs args)
    {
        if (args.Handled || args.KeyModifiers != KeyModifiers.None ||
            args.Key is not (Key.Up or Key.Down or Key.Enter or Key.Tab) ||
            !ReferenceEquals(sender, FileTreeSearchField) || !FileTreeSearchField.IsFocused ||
            !FileTreeSearchField.IsEffectivelyVisible || !FileTreeSearchField.IsEffectivelyEnabled ||
            _workspace is not { IsRightPanelOpen: true, IsFilesTab: true, IsFileTreeVisible: true,
                IsFileContentSearchMode: false, IsOverlayOpen: false, IsSettingsOpen: false, IsModelPickerOpen: false } workspace ||
            !ReferenceEquals(DataContext, workspace) || TopLevel.GetTopLevel(this) is not MainWindow { IsActive: true } window ||
            FilenameEditorComposing())
            return;
        var query = FileTreeSearchField.Text ?? "";
        bool OwnsEditor() => ReferenceEquals(_workspace, workspace) && ReferenceEquals(DataContext, workspace) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), window) && window.IsActive &&
            FileTreeSearchField.IsFocused && FileTreeSearchField.IsEffectivelyVisible && FileTreeSearchField.IsEffectivelyEnabled &&
            FileTreeSearchField.Text == query && !FilenameEditorComposing();
        if (args.Key == Key.Tab)
        {
            if (FileTreeSearchField.CaretIndex == query.Length &&
                FileTreeSearchField.SelectionStart == FileTreeSearchField.SelectionEnd &&
                workspace.CompleteCurrentScopedFilenameSearch(query, OwnsEditor) is { } completed && OwnsEditor())
            {
                FileTreeSearchField.SetCurrentValue(TextBox.TextProperty, completed);
                FileTreeSearchField.CaretIndex = FileTreeSearchField.SelectionStart =
                    FileTreeSearchField.SelectionEnd = completed.Length;
                args.Handled = true;
            }
            return;
        }
        args.Handled = workspace.TryNavigateFilenameSearch(query,
            args.Key == Key.Up ? -1 : args.Key == Key.Down ? 1 : 0, OwnsEditor);
    }

    private bool FilenameEditorComposing() => FileTreeSearchField.GetVisualDescendants().OfType<TextPresenter>()
        .Any(presenter => presenter.PreeditText is { Length: > 0 });

    private IReadOnlyList<ProjectContentMatch>? _projectContentKeyboardRows;
    private ProjectContentMatch? _projectContentKeyboardHit;
    private Button? _projectContentKeyboardButton;

    private void RouteProjectContentSearchKey(object? sender, KeyEventArgs args)
    {
        // The editor owns preedit and processed/dead keys, as well as modified gestures.
        if (args.Handled || args.KeyModifiers != KeyModifiers.None ||
            args.Key is not (Key.Up or Key.Down or Key.Enter) ||
            !ReferenceEquals(sender, FilesContentSearchField) ||
            !FilesContentSearchField.IsFocused || !FilesContentSearchField.IsEffectivelyVisible ||
            !FilesContentSearchField.IsEffectivelyEnabled || ProjectContentEditorComposing() ||
            TopLevel.GetTopLevel(this) is not MainWindow { IsActive: true } window ||
            _workspace is not { IsFilesTab: true, IsRightPanelOpen: true, IsFileTreeVisible: true,
                IsFileContentSearchMode: true, IsSettingsOpen: false, IsOverlayOpen: false, IsModelPickerOpen: false } workspace ||
            !ReferenceEquals(DataContext, workspace) ||
            !string.Equals(FilesContentSearchField.Text, workspace.FileContentSearchQuery, StringComparison.Ordinal))
            return;

        var rows = workspace.FileContentSearchResults;
        if (rows.Count == 0) return;
        var index = 0;
        if (ReferenceEquals(_projectContentKeyboardRows, rows) && _projectContentKeyboardHit is { } selected)
            for (var i = 0; i < rows.Count; i++)
                if (ReferenceEquals(rows[i], selected)) { index = i; break; }

        var step = args.Key == Key.Down ? 1 : args.Key == Key.Up ? -1 : 0;
        var hit = rows[(index + step + rows.Count) % rows.Count];
        if (!workspace.OwnsProjectContentKeyboardResult(rows, hit)) return;
        if (step == 0)
        {
            var open = workspace.OpenFileContentSearchResultCommand;
            if (!open.CanExecute(hit)) return;
            args.Handled = true;
            open.Execute(hit);
            return;
        }

        args.Handled = true;
        ClearProjectContentKeyboardSelection();
        _projectContentKeyboardRows = rows;
        _projectContentKeyboardHit = hit;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_workspace, workspace) || !ReferenceEquals(DataContext, workspace) ||
                !window.IsActive || !ReferenceEquals(TopLevel.GetTopLevel(this), window) ||
                !FilesContentSearchField.IsFocused || ProjectContentEditorComposing() ||
                !ReferenceEquals(_projectContentKeyboardRows, rows) ||
                !ReferenceEquals(_projectContentKeyboardHit, hit) || !workspace.OwnsProjectContentKeyboardResult(rows, hit))
                return;
            var button = FilesContentSearchRows.GetVisualDescendants().OfType<Button>().FirstOrDefault(candidate =>
                candidate.Name == "FilesContentSearchResult" && candidate.IsEffectivelyVisible &&
                ReferenceEquals(candidate.CommandParameter, hit));
            if (button is null) return;
            _projectContentKeyboardButton = button;
            button.Classes.Set("selected", true);
            button.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private bool ProjectContentEditorComposing() => FilesContentSearchField.GetVisualDescendants().OfType<TextPresenter>()
        .Any(presenter => presenter.PreeditText is { Length: > 0 });

    private void ClearProjectContentKeyboardSelection()
    {
        _projectContentKeyboardRows = null;
        _projectContentKeyboardHit = null;
        if (_projectContentKeyboardButton is not { } previous) return;
        _projectContentKeyboardButton = null;
        previous.Classes.Set("selected", false);
    }

    internal bool RouteFileTreeSearchEscape(KeyEventArgs args)
    {
        if (args.Key != Key.Escape || args.KeyModifiers != KeyModifiers.None ||
            !FileTreeSearchField.IsFocused || !FileTreeSearchField.IsEffectivelyVisible ||
            _workspace is not { IsFileTreeVisible: true } workspace) return false;
        if (FileTreeSearchField.GetVisualDescendants().OfType<TextPresenter>()
            .Any(presenter => presenter.PreeditText is { Length: > 0 }))
            return true; // Let the native editor/IME own the key, not global shortcuts.
        if (!_fileTreeSearchEscapeHeld && string.IsNullOrEmpty(FileTreeSearchField.Text)) return false;
        _fileTreeSearchEscapeHeld = true;
        args.Handled = true;
        workspace.FileTreeSearchQuery = "";
        return true;
    }

    private void GitLabDescriptionClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not ToggleButton toggle) return;
        args.Handled = true;
        ClearGitLabDescription();
        if (toggle.IsChecked != true) return;
        if (!toggle.IsEffectivelyVisible || !toggle.IsEffectivelyEnabled || toggle.Parent is not StackPanel host ||
            toggle.DataContext is not GitLabInspectorRow row || _workspace?.ReadGitLabDescription(row) is not { } source)
        {
            toggle.IsChecked = false;
            return;
        }

        var body = new MarkdownBody { InertAttachment = true, JoinGitLabProse = true, SourceText = source };
        host.Children.Insert(host.Children.IndexOf(toggle) + 1, body);
        _gitLabDescription = (toggle, host, body);
    }

    private void ClearGitLabDescription()
    {
        if (_gitLabDescription is not { } active) return;
        _gitLabDescription = null;
        active.Toggle.IsChecked = false;
        active.Host.Children.Remove(active.Body);
    }

    private void LocalIssueThreadPickerSearchKeyDown(object? sender, KeyEventArgs args)
    {
        if (!args.Handled && args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None &&
            ReferenceEquals(sender, LocalIssueThreadPickerSearch) && LocalIssueThreadPickerSearch.IsFocused &&
            _workspace is { IsLocalIssueThreadPickerOpen: true } owner)
        {
            owner.CancelLocalIssueThreadPickerCommand.Execute(null);
            if (LocalIssueAssociationButton.IsEffectivelyVisible) LocalIssueAssociationButton.Focus();
            args.Handled = true;
        }
    }

    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is MainWindowViewModel workspace && ReferenceEquals(workspace, _workspace))
        {
            RetireInvalidFileTabMiddlePress();
            ObserveInspectorRasterZoom(args.PropertyName);
            ObserveInspectorStyledReadingSize(args.PropertyName);
            ObserveDiffWrap(args.PropertyName);
            ObserveDiffCurrentFileContext();
            ObserveDiffSyntax(args.PropertyName);
            if (args.PropertyName is nameof(MainWindowViewModel.SelectedPullRequest) or
                nameof(MainWindowViewModel.ActivePullRequestSubTab) or nameof(MainWindowViewModel.IsPrDescriptionExpanded) or
                nameof(MainWindowViewModel.ActiveRightPanelTab) or nameof(MainWindowViewModel.IsRightPanelOpen) or
                nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.ComposerDraftVisit) or
                nameof(MainWindowViewModel.IsViewingNativeAgent) or
                nameof(MainWindowViewModel.IsOverlayOpen) or nameof(MainWindowViewModel.IsSettingsOpen) or
                nameof(MainWindowViewModel.IsModelPickerOpen))
                QueuePrSummaryFootnoteScope();
            if (args.PropertyName == nameof(MainWindowViewModel.IsLocalIssueThreadPickerOpen) &&
                workspace.IsLocalIssueThreadPickerOpen)
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(workspace, _workspace) && workspace.IsLocalIssueThreadPickerOpen &&
                        LocalIssueThreadPickerSearch.IsEffectivelyVisible)
                        LocalIssueThreadPickerSearch.Focus();
                }, DispatcherPriority.Loaded);
            RetireInvalidFileTreeCopyPath();
            RetireInvalidInspectorFileTabCopyPath();
            RetireInvalidInspectorFileTabCloseOthers();
            if (args.PropertyName is nameof(MainWindowViewModel.FileContentSearchResults) or
                nameof(MainWindowViewModel.FileContentSearchQuery) or nameof(MainWindowViewModel.IsFileContentSearchMode) or
                nameof(MainWindowViewModel.IsFileTreeVisible) or nameof(MainWindowViewModel.IsFilesTab) or
                nameof(MainWindowViewModel.IsRightPanelOpen) or nameof(MainWindowViewModel.ActiveThread) or
                nameof(MainWindowViewModel.DraftProject) or nameof(MainWindowViewModel.IsSettingsOpen) or
                nameof(MainWindowViewModel.IsOverlayOpen) or nameof(MainWindowViewModel.IsModelPickerOpen))
                ClearProjectContentKeyboardSelection();
            if (_diffJumpOpening is { } diffJump && !HasCurrentDiffJumpOpening(diffJump))
                RetireDiffJumpOpening();
            else if (_diffJumpOpening is { } currentJump &&
                     args.PropertyName == nameof(MainWindowViewModel.DiffJumpRows))
                RefreshDiffJumpBatch(currentJump);
            if (args.PropertyName is nameof(MainWindowViewModel.IsFileContentSearchMode) or
                nameof(MainWindowViewModel.IsFilesTab) or nameof(MainWindowViewModel.IsRightPanelOpen) or
                nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject))
                workspace.RetireFilenameKeyboardSearch();
            if (args.PropertyName == nameof(MainWindowViewModel.FilenameKeyboardActiveRow) &&
                workspace.FilenameKeyboardActiveRow is { } row)
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(workspace, _workspace) && ReferenceEquals(workspace.FilenameKeyboardActiveRow, row) &&
                        InspectorFileTreeRows.IsEffectivelyVisible && workspace.VisibleFileTreeNodes.Contains(row))
                        InspectorFileTreeRows.ScrollIntoView(row);
                }, DispatcherPriority.Loaded);
        }
        if (_issueCommentIntent is { } commentIntent)
        {
            if (!OwnsIssueCommentIntent(commentIntent))
                RetireIssueCommentIntent();
            else if (args.PropertyName is nameof(MainWindowViewModel.IsConversationWindowForeground) or
                nameof(MainWindowViewModel.IsSettingsOpen) or nameof(MainWindowViewModel.IsOverlayOpen))
                PostIssueCommentWake();
        }
        if (_fileTreePathHint is not null && args.PropertyName is
            (nameof(MainWindowViewModel.FileTreeSearchQuery) or nameof(MainWindowViewModel.IsFileContentSearchMode) or
             nameof(MainWindowViewModel.IsFilesTab) or nameof(MainWindowViewModel.IsRightPanelOpen) or
             nameof(MainWindowViewModel.IsFileTreeVisible) or nameof(MainWindowViewModel.ActiveThread) or
             nameof(MainWindowViewModel.DraftProject) or nameof(MainWindowViewModel.IsSettingsOpen) or
             nameof(MainWindowViewModel.IsOverlayOpen) or nameof(MainWindowViewModel.IsModelPickerOpen))) CloseFileTreePathHint();
        // A Changes → Files → Changes transition can finish before the queued
        // pass runs. Re-entering the same scope still needs a new observed layout.
        if (_diffBodyPass is not null && args.PropertyName is
            (nameof(MainWindowViewModel.ActiveRightPanelTab) or nameof(MainWindowViewModel.IsRightPanelOpen)))
            RetireDiffBodyPass();
        if (args.PropertyName is nameof(MainWindowViewModel.SideThread) or nameof(MainWindowViewModel.ActiveThread)
            or nameof(MainWindowViewModel.ActiveRightPanelTab) or nameof(MainWindowViewModel.IsRightPanelOpen)
            or nameof(MainWindowViewModel.IsSettingsOpen) or nameof(MainWindowViewModel.IsOverlayOpen)
            or nameof(MainWindowViewModel.IsModelPickerOpen))
            CloseSideModelFlyout();
        if (args.PropertyName == nameof(MainWindowViewModel.DeferredDiffPath))
            InspectorDiffScroll.InvalidateArrange();

        if (args.PropertyName is nameof(MainWindowViewModel.GitLabRows) or nameof(MainWindowViewModel.HasGitLabConsent)
            or nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject)
            or nameof(MainWindowViewModel.IsRightPanelOpen) or nameof(MainWindowViewModel.ActiveRightPanelTab))
            ClearGitLabDescription();

        if (args.PropertyName is (nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject)
                or nameof(MainWindowViewModel.IsRightPanelOpen) or nameof(MainWindowViewModel.ActiveRightPanelTab)
                or nameof(MainWindowViewModel.IsDiffBasePickerScopeCurrent)) &&
            _workspace is { IsDiffBasePickerScopeCurrent: false } &&
            DiffCompareTargetButton.Flyout is { IsOpen: true } stale)
            stale.Hide();

        if (args.PropertyName is nameof(MainWindowViewModel.ActiveInspectorFile) ||
            (args.PropertyName is nameof(MainWindowViewModel.IsInspectorTextEditing) &&
             _workspace?.IsInspectorTextEditing != true))
            ResetInspectorEditorFind();

        if (args.PropertyName is nameof(MainWindowViewModel.ActiveInspectorFile) or nameof(MainWindowViewModel.IsInspectorTextEditing)
            or nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject))
            RefreshInspectorMarkdown(reset: true);
        else if (args.PropertyName is nameof(MainWindowViewModel.InspectorTextDraft) or
                 nameof(MainWindowViewModel.CanPreviewInspectorMarkdown))
            RefreshInspectorMarkdown(reset: false);
        else if (_workspace?.IsInspectorTextEditing != true && args.PropertyName is
            (nameof(MainWindowViewModel.CanPreviewLargeMarkdown) or nameof(MainWindowViewModel.IsFilesTab)
            or nameof(MainWindowViewModel.IsFileViewerVisible) or nameof(MainWindowViewModel.IsRightPanelOpen)
            or nameof(MainWindowViewModel.ActiveRightPanelTab)))
            RefreshInspectorMarkdown(reset: true);
        if (args.PropertyName is nameof(MainWindowViewModel.IsFilesTab) or nameof(MainWindowViewModel.IsRightPanelOpen)
            or nameof(MainWindowViewModel.IsFileViewerVisible) or nameof(MainWindowViewModel.ComposerDraftVisit)
            or nameof(MainWindowViewModel.IsSavingInspectorText) or nameof(MainWindowViewModel.IsInspectorTextWriteLocked))
            RefreshMarkdownHeadingNavigation();
        ObserveInspectorEditUndo(args.PropertyName);
        if (ObserveInspectorTerminalFocusChange(args.PropertyName)) return;
        ObserveInspectorSourceViewport(args.PropertyName);
        if (args.PropertyName is not (nameof(MainWindowViewModel.ActiveInspectorFile) or nameof(MainWindowViewModel.IsFilesTab)) ||
            _workspace?.IsFilesTab != true)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            // Native source has an owned layout-aware reveal. Keep the
            // nearest-line fallback for static and unrelated previews only.
            if (_workspace is not { IsFilesTab: true } workspace || workspace.InspectorSourceViewportReady) return;
            var lines = workspace.InspectorFileLines;
            for (var index = 0; index < lines.Count; index++)
                if (lines[index].IsTarget && FileLines.ContainerFromIndex(index) is Control line)
                {
                    line.BringIntoView();
                    break;
                }
        }, DispatcherPriority.Loaded);
    }

    private void HandleLauncherShortcut(object? sender, KeyEventArgs args)
    {
        if (_workspace is not { IsInspectorGuide: true, IsRightPanelOpen: true, IsOverlayOpen: false,
                IsSettingsOpen: false, IsModelPickerOpen: false } workspace ||
            !LauncherRows.IsKeyboardFocusWithin || LauncherShortcut(args) is not { } tab ||
            !LauncherRows.Children.OfType<Button>().Any(button => button.CommandParameter is string id &&
                id == tab && button.IsEffectivelyVisible && button.IsEffectivelyEnabled)) return;
        workspace.SelectInspectorTabCommand.Execute(tab);
        args.Handled = true;
    }

    internal static string? LauncherShortcut(KeyEventArgs args)
    {
        if (args.Handled || args.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift) ||
            args.ConsumedModifiers is { } consumed && (consumed & (KeyModifiers.Control | KeyModifiers.Alt)) != 0 ||
            args.Key != Key.None && args.Key is < Key.A or > Key.Z) return null;

        var symbol = args.KeySymbol;
        if (!string.IsNullOrEmpty(symbol) && !(symbol.Length == 1 && char.IsAsciiLetter(symbol[0])))
        {
            // Unlike general command chords, surface keys never fall back for Latin
            // layout text, punctuation or dead keys. A mark or a multi-rune Arabic
            // letter sequence can still represent one physical press.
            foreach (var rune in symbol.EnumerateRunes())
            {
                if (new Codepoint((uint)rune.Value).Script == Script.Latin ||
                    !Rune.IsLetter(rune) && Rune.GetUnicodeCategory(rune) is not
                        (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
                    return null;
            }
            symbol = args.PhysicalKey.ToString();
        }
        return ClassifyLauncherKey(true, args.Key, args.KeyModifiers, symbol);
    }

    internal static string? ClassifyLauncherKey(bool isGuide, Key key, KeyModifiers modifiers, string? symbol)
    {
        if (!isGuide || modifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return null;
        if (string.IsNullOrEmpty(symbol) && modifiers == KeyModifiers.None) symbol = key.ToString();
        if (symbol is not [var letter] || !char.IsAsciiLetter(letter)) return null;
        return char.ToUpperInvariant(letter) switch
        {
            'B' => "Preview", 'T' => "Terminal", 'F' => "Files", 'D' => "Diff", 'P' => "PR",
            'L' => "Linked", 'G' => "GitLab", 'M' => "Devices", 'S' => "Side Thread", _ => null
        };
    }

    private void EnableTabDrag(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button button || button.Tag is true)
            return;

        button.Tag = true;
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                _tabPress = e;
                _tabPressPoint = e.GetPosition(this);
            }
        }, RoutingStrategies.Tunnel);
        button.PointerReleased += (_, _) => _tabPress = null;
        button.PointerMoved += StartTabDrag;
        DragDrop.SetAllowDrop(button, true);
        button.AddHandler(DragDrop.DragOverEvent, ShowTabDropTarget);
        button.AddHandler(DragDrop.DragLeaveEvent, (_, _) => ClearTabDropTarget(button));
        button.AddHandler(DragDrop.DropEvent, DropTab);
    }

    private async void StartTabDrag(object? sender, PointerEventArgs args)
    {
        if (_tabPress is not { } start || sender is not Button { DataContext: InspectorTab tab } ||
            !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var delta = args.GetPosition(this) - _tabPressPoint;
        if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 7)
            return;

        _tabPress = null;
        _draggingTab = tab;
        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.Create(PanelDrag, tab.Id));
        try
        {
            await DragDrop.DoDragDropAsync(start, transfer, DragDropEffects.Move);
        }
        finally
        {
            _draggingTab = null;
        }
    }

    private void ShowTabDropTarget(object? sender, DragEventArgs args)
    {
        if (sender is not Button { DataContext: InspectorTab target } button)
            return;
        ClearTabDropTarget(button);
        var valid = _draggingTab is { } source && source.Id != target.Id &&
            args.DataTransfer.TryGetValue(PanelDrag) == source.Id;
        args.DragEffects = valid ? DragDropEffects.Move : DragDropEffects.None;
        if (valid)
            button.Classes.Add(args.GetPosition(button).X >= button.Bounds.Width / 2 ? "panel-drop-after" : "panel-drop-before");
        args.Handled = true;
    }

    private static void ClearTabDropTarget(Button button)
    {
        button.Classes.Remove("panel-drop-after");
        button.Classes.Remove("panel-drop-before");
    }

    private void DropTab(object? sender, DragEventArgs args)
    {
        if (sender is not Button { DataContext: InspectorTab target } button)
            return;
        ClearTabDropTarget(button);
        if (_draggingTab is { } source && args.DataTransfer.TryGetValue(PanelDrag) == source.Id)
        {
            _workspace?.MoveInspectorTab(source, target, args.GetPosition(button).X >= button.Bounds.Width / 2);
            args.DragEffects = DragDropEffects.Move;
            args.Handled = true;
        }
    }

    private void OpenIssues(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace)
        {
            workspace.Settings.OpenPage("Issues");
            workspace.IsSettingsOpen = true;
        }
    }

    private async void CopyDiffPathClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Control { Tag: string path } && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(path);
    }

    private async void CopyPrCheckoutClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Control { Tag: string cmd } && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(cmd);
    }

    private Control? _contextHighlightedRow;

    private void FileTreeRowContextRequested(object? sender, ContextRequestedEventArgs args)
    {
        _contextHighlightedRow?.Classes.Remove("contextOpen");
        if (sender is Control row)
        {
            _contextHighlightedRow = row;
            row.Classes.Add("contextOpen");
        }
    }

    private void FileTreeContextMenuClosed(object? sender, RoutedEventArgs args)
    {
        _contextHighlightedRow?.Classes.Remove("contextOpen");
        _contextHighlightedRow = null;
    }

    private void FileTreeOpenClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: FileTreeNode node } && DataContext is MainWindowViewModel workspace)
            workspace.ActivateFileTreeNodeCommand.Execute(node);
    }

    private void FileTreeOpenWithEditorClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: FileTreeNode node, Header: string editor } && DataContext is MainWindowViewModel workspace)
        {
            workspace.DetailsEditor = editor;
            workspace.OpenPathInConfiguredEditor(node.FullPath);
        }
    }

    private void FileTreeOpenInEditorClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: FileTreeNode node } && DataContext is MainWindowViewModel workspace)
            workspace.OpenPathInConfiguredEditor(node.FullPath);
    }

    private void FileTreeRevealInFinderClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: FileTreeNode node } && DataContext is MainWindowViewModel workspace)
            workspace.RevealPathInSystemFileManager(node.FullPath);
    }

    private async void FileTreeCopyRelativePathClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: FileTreeNode node } && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(node.RelativePath);
    }

    private void FileTreeDeleteClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: FileTreeNode node } && DataContext is MainWindowViewModel workspace)
            workspace.DeleteFileTreePath(node);
    }
}
