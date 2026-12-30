using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using System.Windows.Input;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace LiberCode.Views;

internal sealed record PalettePicker(bool SwitchConversation, ProjectOption? Project = null);

internal sealed record WorkspacePaletteItem(string Label, string Category, string Keywords, string? Shortcut,
    Action Execute, Func<bool>? Available = null, string? Detail = null, int Kind = 0,
    DateTimeOffset? LastActivity = null, bool IsPinned = false, bool IsSettled = false)
{
    internal string StableId { get; init; } = "";
    internal (int Quality, bool IsUser)? MessageRank { get; init; }
    internal string BranchTerm { get; init; } = "";
    internal string? LocalThreadContext { get; init; }
    // Passive current owner for the narrowly scoped joined-title display preference.
    internal Func<bool>? JoinedTitleDisplayOrderOwner { get; init; }
    internal Func<bool?>? UntouchedAutomationDisplayOwner { get; init; }
    internal string? ThreadId { get; init; }
    internal bool MatchesLinkedPullRequest { get; init; }
    internal PalettePicker? OpensPicker { get; init; }
    internal bool OpensFiles { get; init; }
    internal int WorkspaceFocusDirection { get; init; }
    internal bool RestorePreviousFocus { get; init; }
    internal bool CanRun => Available?.Invoke() != false;
}

/// <summary>Keyboard-first desktop palette over the same commands as the main window and settings.</summary>
internal sealed partial class WorkspaceCommandPalette : Window
{
    private readonly IReadOnlyList<WorkspacePaletteItem> _catalog;
    private readonly MainWindowViewModel _workspace;
    private Action<ProjectOption>? _startChosenProject;
    private readonly IReadOnlyList<PaletteThreadPick> _threadPicks;
    private ThreadSearchQuery _displayQuery = new("");
    private readonly Stack<(PalettePicker? Picker, string Query)> _parents = new();
    private PalettePicker? _picker;
    private CancellationTokenSource? _messageSearch;
    private string _renderedQuery = "";
    private (Key Key, PhysicalKey Physical)? _heldOpeningShortcut;
    private bool _backspaceDown;
    private bool _backspaceClaimed;
    private IReadOnlyDictionary<string, string> _pullRequestBadges = new Dictionary<string, string>();
    private bool _badgeRefreshQueued;
    private bool _catalogRefreshPending;
    private bool _catalogRefreshPosted;
    private readonly record struct SemanticRank(int Kind, int Score, DateTimeOffset ExactAt,
        bool Whole, DateTimeOffset PickAt);
    private Dictionary<string, SemanticRank> _displayRanks = new(StringComparer.Ordinal);

    private readonly Button _back = new() { Content = UiText.T("返回"), Classes = { "ghost" }, IsVisible = false };
    private readonly TextBlock _heading = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
    // Retain exactly one overflow character so overlong entries cannot
    // silently become a different, valid 200-character query.
    private readonly TextBox _query = new() { Name = "PaletteSearchBox", Classes = { "compact" }, Height = 36,
        MaxLength = ThreadSearchQuery.MaximumLength + 1 };
    private readonly ListBox _items = new() { Name = "PaletteResults", Background = Brushes.Transparent };
    private readonly TextBlock _status = new() { Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly KeyModifiers _primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
    internal const string Caption = "命令面板";

    internal static WorkspaceCommandPalette ForSidebarNewConversation(MainWindowViewModel workspace,
        Action<ProjectOption> startChosenProject) => new(workspace, null, startChosenProject, null);

    internal WorkspaceCommandPalette(MainWindowViewModel workspace, Action? openLocalWorkflow = null,
        Action? openScratch = null)
        : this(workspace, openLocalWorkflow, null, openScratch) { }

    private WorkspaceCommandPalette(MainWindowViewModel workspace, Action? openLocalWorkflow,
        Action<ProjectOption>? startChosenProject, Action? openScratch)
    {
        _workspace = workspace;
        _startChosenProject = startChosenProject;
        _intent = startChosenProject is null ? PaletteIntent.Command : PaletteIntent.NewIn;
        _threadPicks = workspace.PaletteThreadPicks();
        _catalog = BuildCatalog(workspace, openLocalWorkflow, openScratch)
            .Select((item, index) => item with { StableId = $"command:{index}" }).ToArray();
        Title = UiText.T(Caption);
        Width = 530;
        Height = 420;
        MinWidth = 360;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _query.PlaceholderText = UiText.T("搜索命令…");
        AutomationProperties.SetName(this, Title);
        AutomationProperties.SetName(_query, UiText.T("搜索命令"));
        AutomationProperties.SetHelpText(_query, UiText.T("使用方向键浏览，Enter 执行，Esc 关闭。"));
        AutomationProperties.SetName(_items, UiText.T("命令结果"));
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _items.ItemTemplate = new FuncDataTemplate<WorkspacePaletteItem>((item, _) => item is null ? null : Row(item));
        _items.ContainerPrepared += (_, args) =>
        {
            if (args.Container is ListBoxItem { DataContext: WorkspacePaletteItem item } container)
            {
                AutomationProperties.SetName(container, item.Label);
                AutomationProperties.SetHelpText(container, DescribeAccessible(item));
            }
        };
        _items.AddHandler(PointerPressedEvent, TrackPointerIntent, RoutingStrategies.Tunnel, handledEventsToo: true);
        _items.AddHandler(PointerReleasedEvent, InvokePointer, RoutingStrategies.Bubble, handledEventsToo: true);
        // A release elsewhere in the window also ends a list gesture, without
        // executing anything. Run after the list's own release handler.
        AddHandler(PointerReleasedEvent, (_, args) => RetirePointerRelease(args),
            RoutingStrategies.Bubble, handledEventsToo: true);

        _heading.Text = Title;
        _back.Click += (_, _) => GoBack();
        var close = new Button { Content = UiText.T("关闭"), Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(close, UiText.T("关闭命令面板"));
        close.Click += (_, _) => Close();
        _addProjectMode.Content = UiText.T("添加项目");
        _addProjectMode.Click += (_, _) => SwitchToAddProject();
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Children = { _back, _heading, _addProjectMode, close } };
        Grid.SetColumn(_heading, 1);
        Grid.SetColumn(_addProjectMode, 2);
        Grid.SetColumn(close, 3);
        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"),
            RowSpacing = 9,
            Margin = new Thickness(16, 12),
            Children = { header, _query, _items, _modeContent, _status }
        };
        Grid.SetRow(_query, 1);
        Grid.SetRow(_items, 2);
        Grid.SetRow(_modeContent, 2);
        Grid.SetRow(_status, 3);
        KeyboardNavigation.SetTabNavigation(layout, KeyboardNavigationMode.Cycle);
        Content = layout;
        _query.TextChanged += (_, _) => Refresh();
        _query.LostFocus += (_, _) => ResetBackspaceHold();
        _query.DetachedFromVisualTree += (_, _) => ResetBackspaceHold();
        Closed += (_, _) =>
        {
            ResetBackspaceHold();
            if (_files is { } unclaimed) _workspace.RetirePaletteFiles(unclaimed);
            _files = null;
            ClearPointerIntent();
            _messageSearch?.Cancel();
            _workspace.Threads.CollectionChanged -= PaletteCatalogChanged;
            _workspace.Projects.CollectionChanged -= PaletteCatalogChanged;
            _workspace.InspectorRecentPullRequests.CollectionChanged -= PullRequestRowsChanged;
            _workspace.PropertyChanged -= PullRequestContextChanged;
            _workspace.PalettePullRequestLinksChanged -= QueuePullRequestBadgeRefresh;
        };
        Opened += (_, _) =>
        {
            _workspace.Threads.CollectionChanged += PaletteCatalogChanged;
            _workspace.Projects.CollectionChanged += PaletteCatalogChanged;
            _workspace.InspectorRecentPullRequests.CollectionChanged += PullRequestRowsChanged;
            _workspace.PropertyChanged += PullRequestContextChanged;
            _workspace.PalettePullRequestLinksChanged += QueuePullRequestBadgeRefresh;
            QueuePullRequestBadgeRefresh();
            Dispatcher.UIThread.Post(() => { if (IsVisible) _query.Focus(); }, DispatcherPriority.Input);
        };
        AddHandler(KeyDownEvent, HandlePaletteKeys, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, args) =>
        {
            if (args.Key == Key.P) _fileChordDown = false;
            if (IsBackspaceKey(args)) ResetBackspaceHold();
            if (IsOpeningKey(args)) _heldOpeningShortcut = null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) =>
        {
            _heldOpeningShortcut = null;
            _fileChordDown = false;
            ResetBackspaceHold();
            ClearPointerIntent();
            PostCatalogRefresh();
        };
        if (_startChosenProject is not null)
        {
            _picker = new(SwitchConversation: false);
            ShowQuery("");
        }
        else Refresh();
    }

    private static string Describe(WorkspacePaletteItem item) => item.Shortcut is { } key
        ? $"{item.Category} · {key}" : item.Detail is { Length: > 0 } detail ? $"{item.Category} · {detail}" : item.Category;

    private static string DescribeAccessible(WorkspacePaletteItem item) => item.LocalThreadContext is { } context
        ? $"{Describe(item)} · {context}" : Describe(item);

    private Control Row(WorkspacePaletteItem item)
    {
        var label = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        var offset = 0;
        foreach (var span in _displayQuery.PaletteHighlightSpans(item.Label))
        {
            if (span.Start > offset) label.Inlines!.Add(new Run { Text = item.Label[offset..span.Start] });
            offset = span.Start + span.Length;
            label.Inlines!.Add(new Run { Text = item.Label[span.Start..offset], FontWeight = FontWeight.SemiBold });
        }
        if (offset < item.Label.Length) label.Inlines!.Add(new Run { Text = item.Label[offset..] });
        var number = item.Kind == 2 ? item.Shortcut : null;
        var detail = new TextBlock { Text = number is null ? Describe(item) : item.Category,
            Classes = { "muted" }, FontSize = 11, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12,
            Margin = new Thickness(5, 4), Children = { label, detail } };
        Grid.SetColumn(detail, 1);
        if (item.LocalThreadContext is { } context)
        {
            // Keep the existing category/PR badge column intact. Place the
            // passive checkout context beneath the title instead of forcing
            // it into the narrow trailing status area.
            var subtitle = new TextBlock
            {
                Text = context, FontSize = 11, Classes = { "muted" },
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTip.SetTip(subtitle, context);
            grid.Children.Remove(label);
            var titleAndContext = new StackPanel { Spacing = 2, Children = { label, subtitle } };
            grid.Children.Insert(0, titleAndContext);
        }
        if (item is { Kind: 1, ThreadId: { } })
        {
            var badge = new TextBlock
            {
                Tag = item, Classes = { "paletteLinkedPullRequestBadge", "muted" },
                FontSize = 11, MaxWidth = 155, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ApplyPullRequestBadge(badge, item);
            grid.Children.Remove(detail);
            detail.MaxWidth = 82;
            var details = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 7, Children = { detail, badge }
            };
            Grid.SetColumn(details, 1);
            grid.Children.Add(details);
        }
        if (number is not null)
        {
            // Truncate long checkout paths, never the digit the user needs to press.
            grid.ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto");
            detail.MaxWidth = 160;
            var key = new TextBlock { Text = number, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(key, 2);
            grid.Children.Add(key);
        }
        AutomationProperties.SetName(grid, item.Label);
        AutomationProperties.SetHelpText(grid, DescribeAccessible(item));
        return grid;
    }

    private void PaletteCatalogChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (!CanLiveRefreshCatalog) return;
        _catalogRefreshPending = true;
        PostCatalogRefresh();
    }

    private bool CanLiveRefreshCatalog =>
        IsVisible && _intent == PaletteIntent.Command && _picker is null && !_settingMode;

    private void PostCatalogRefresh()
    {
        if (!_catalogRefreshPending || _catalogRefreshPosted || !CanLiveRefreshCatalog || _pressedPointer is not null) return;
        _catalogRefreshPosted = true;
        var visit = _modeVisit;
        var query = _renderedQuery;
        Dispatcher.UIThread.Post(() =>
        {
            _catalogRefreshPosted = false;
            if (!_catalogRefreshPending || !CanLiveRefreshCatalog || _pressedPointer is not null) return;
            if (visit == _modeVisit && query == _renderedQuery && query == (_query.Text ?? ""))
                Refresh(keepCurrentOrder: true);
            else
                PostCatalogRefresh();
        }, DispatcherPriority.Background);
    }

    private void Refresh(bool keepCurrentOrder = false)
    {
        if (_settingMode || _intent == PaletteIntent.AddProject) return;
        ClearPointerIntent();
        if (_intent == PaletteIntent.Files)
        {
            UpdateFileRows();
            return;
        }
        _catalogRefreshPending = false;
        _messageSearch?.Cancel();
        _messageSearch = null;
        var selected = _items.SelectedItem as WorkspacePaletteItem;
        var currentQuery = _query.Text ?? "";
        var prior = keepCurrentOrder && currentQuery == _renderedQuery && _picker is null
            ? _items.Items.OfType<WorkspacePaletteItem>().ToArray() : Array.Empty<WorkspacePaletteItem>();
        var order = prior.Length == 0 ? null : prior
            .Where(item => _displayRanks.ContainsKey(item.StableId))
            .ToLookup(item => _displayRanks[item.StableId], item => item.StableId);
        _displayRanks = new(StringComparer.Ordinal);
        _renderedQuery = currentQuery;
        var list = _picker switch
        {
            null => RankQueryCore(_catalog, WorkspaceResults(), _renderedQuery, out _displayQuery, _threadPicks, order, _displayRanks),
            { Project: { } project } => ThreadChoices(project),
            { } picker => ProjectChoices(picker.SwitchConversation)
        };
        if (_intent == PaletteIntent.Command && _picker is null && _renderedQuery.Length == 0)
        {
            // The blank root keeps its existing command ranking. Append only
            // bounded ordinary local recents, not project or search results.
            list = list.Concat(WorkspaceResults(_workspace.PaletteRecentThreads(_threadPicks, DateTimeOffset.UtcNow))).ToArray();
        }
        var searchBodies = _picker is null && !_renderedQuery.StartsWith('>') &&
            _displayQuery.IsPaletteQueryWithinLimit && _displayQuery.CanSearchMessages;
        if (searchBodies && prior.Length > 0)
        {
            // Keep same-query message hits only while their exact underlying thread
            // record is current and no stronger direct row now owns the thread.
            var primaryIds = list.Select(item => item.ThreadId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            list = list.Concat(prior.Where(item => item.MessageRank is not null &&
                item.ThreadId is { } id && !primaryIds.Contains(id) && item.CanRun)).ToArray();
        }
        var rows = searchBodies ? new ObservableCollection<WorkspacePaletteItem>(list) : null;
        _items.ItemsSource = rows is null ? list : rows;
        // This does not change _items or the current message search.
        RefreshPullRequestBadges(list);
        var index = keepCurrentOrder && selected is { StableId.Length: > 0 }
            ? Array.FindIndex(list, item => item.StableId == selected.StableId)
            : Array.IndexOf(list, selected);
        _items.SelectedIndex = list.Length == 0 ? -1 : Math.Max(index, 0);
        var help = UiText.T(_picker switch
        {
            null => "使用方向键浏览，Enter 执行，Esc 关闭。",
            { Project: not null } => "按 Enter 切换会话，Esc 返回。",
            _ => "按数字快捷键或 Enter 选择项目，Esc 返回。"
        });
        AutomationProperties.SetHelpText(_query, help);
        _status.Text = !_displayQuery.IsPaletteQueryWithinLimit ? UiText.T("搜索词过长（最多 200 字符）。") :
            list.Length != 0 ? help :
            UiText.T(_picker?.Project is not null ? "未找到匹配的会话。" :
                rows is null ? "未找到匹配的命令。" : "正在搜索会话消息…");
        if (rows is not null)
        {
            _messageSearch = new CancellationTokenSource();
            _ = AppendMessagesAsync(rows, _renderedQuery, _displayQuery, help, _messageSearch);
        }
    }

    private void PullRequestRowsChanged(object? sender, NotifyCollectionChangedEventArgs args) =>
        QueuePullRequestBadgeRefresh();

    private void PullRequestContextChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainWindowViewModel.ActiveThread) && CanLiveRefreshCatalog &&
            _renderedQuery.Length == 0 && string.IsNullOrEmpty(_query.Text))
        {
            // Only the blank Recent projection depends on the current thread.
            // Preserve the existing deferred refresh and pointer ownership.
            _catalogRefreshPending = true;
            PostCatalogRefresh();
        }
        if (args.PropertyName is nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject) or
            nameof(MainWindowViewModel.IsDiffLoading) or nameof(MainWindowViewModel.InspectorGitHubStatus) or
            nameof(MainWindowViewModel.ActiveRightPanelTab) or nameof(MainWindowViewModel.IsRightPanelOpen))
            QueuePullRequestBadgeRefresh();
    }

    private void QueuePullRequestBadgeRefresh()
    {
        if (_badgeRefreshQueued || !IsVisible || _intent is PaletteIntent.Files or PaletteIntent.AddProject) return;
        var visit = _modeVisit;
        _badgeRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _badgeRefreshQueued = false;
            if (IsVisible && visit == _modeVisit) RefreshPullRequestBadges(_items.Items.OfType<WorkspacePaletteItem>());
        }, DispatcherPriority.Background);
    }

    private void RefreshPullRequestBadges(IEnumerable<WorkspacePaletteItem> items)
    {
        // No Refresh(): changing a passive observation must not replace native
        // rows, reset selection, or cancel the ongoing optional message search.
        string[] visible = _picker is null
            ? items.Where(item => item.Kind == 1).Select(item => item.ThreadId)
                .OfType<string>().Distinct(StringComparer.Ordinal).Take(100).ToArray()
            : [];
        var query = _displayQuery.LiteralQuery;
        var explicitLink = query.StartsWith('#') || query.StartsWith("https://github.com/", StringComparison.Ordinal);
        _pullRequestBadges = visible.Length == 0
            ? new Dictionary<string, string>()
            : _workspace.PalettePullRequestBadges(explicitLink ? query : null, visible);
        foreach (var badge in _items.GetVisualDescendants().OfType<TextBlock>())
            if (badge.Classes.Contains("paletteLinkedPullRequestBadge") && badge.Tag is WorkspacePaletteItem item)
                ApplyPullRequestBadge(badge, item);
    }

    private void ApplyPullRequestBadge(TextBlock badge, WorkspacePaletteItem item)
    {
        string? text = null;
        if (item.ThreadId is { } id) _pullRequestBadges.TryGetValue(id, out text);
        badge.Text = text;
        badge.IsVisible = text is not null;
        AutomationProperties.SetName(badge, text ?? "");
    }

    private async Task AppendMessagesAsync(ObservableCollection<WorkspacePaletteItem> rows, string text,
        ThreadSearchQuery query, string help, CancellationTokenSource source)
    {
        using (source)
        {
            var token = source.Token;
            try
            {
                await Task.Delay(120, token);
                var listed = rows.Select(item => item.ThreadId).OfType<string>().ToHashSet(StringComparer.Ordinal);
                var candidates = _workspace.PaletteThreads().Where(thread => !listed.Contains(thread.ThreadId)).ToArray();
                var matches = await Task.Run(() => query.RankPaletteMessages(candidates, token), token);
                if (token.IsCancellationRequested || _messageSearch != source || !IsVisible ||
                    _intent != PaletteIntent.Command || !ReferenceEquals(_items.ItemsSource, rows) ||
                    _picker is not null || _query.Text != text) return;

                // Append rather than replacing the list under a keyboard selection.
                var current = _workspace.PaletteThreads().ToDictionary(thread => thread.ThreadId, StringComparer.Ordinal);
                var firstMessage = rows.Count(row => row.MessageRank is null);
                foreach (var (thread, hit) in matches)
                {
                    if (!ReferenceEquals(current.GetValueOrDefault(thread.ThreadId), thread)) continue;
                    var rank = (Quality: hit.Quality, IsUser: hit.IsUser);
                    var index = firstMessage;
                    while (index < rows.Count && rows[index].MessageRank is { } existing &&
                        existing.CompareTo(rank) >= 0) index++;
                    if (index >= firstMessage + 50) continue;
                    rows.Insert(index, new WorkspacePaletteItem(thread.Title, UiText.T(hit.IsUser ? "你" : "智能体"), "", null,
                        () => _ = _workspace.OpenPaletteMessageAsync(thread, hit, text),
                        () => ReferenceEquals(_workspace.FindPaletteThread(thread.ThreadId), thread),
                        Detail: hit.Snippet, Kind: 1)
                    { ThreadId = thread.ThreadId, StableId = $"message:{thread.ThreadId}", MessageRank = rank });
                    if (rows.Count > firstMessage + 50) rows.RemoveAt(rows.Count - 1);
                }
                if (rows.Count > 0 && _items.SelectedIndex < 0) _items.SelectedIndex = 0;
                _status.Text = rows.Count == 0 ? UiText.T("未找到匹配的命令。") : help;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (_messageSearch == source) _messageSearch = null;
            }
        }
    }

    private WorkspacePaletteItem[] ProjectChoices(bool switchConversation)
    {
        _displayQuery = new ThreadSearchQuery(_renderedQuery);
        var visible = switchConversation
            ? _workspace.PaletteThreads().Select(thread => thread.ProjectId).ToHashSet(StringComparer.Ordinal) : null;
        // Preserve pinned/manual order and number only the filtered projects.
        return _workspace.NewThreadProjectOptions.Where(project => !project.IsArchived && !project.IsRemote &&
                (_startChosenProject is null || _workspace.CanOpenPaletteDraft(project)) &&
                (visible is null || visible.Contains(project.Id)) && _displayQuery.ScorePaletteTerm(project.Name) >= 0)
            .Select((project, index) =>
            {
                var path = ThreadSearchQuery.ProjectSearchPathTerm(project.Location);
                var key = index < 9 ? _workspace.ShortcutModifier + (index + 1) : null;
                if (!switchConversation)
                    return new WorkspacePaletteItem(project.Name, path, "", key,
                        () =>
                        {
                            if (_startChosenProject is { } start) start(project);
                            else _workspace.OpenPaletteDraft(project);
                        }, () => _workspace.CanOpenPaletteDraft(project), Kind: 2);
                return new WorkspacePaletteItem(project.Name, path, "", key, static () => { },
                    () => _workspace.IsPaletteProject(project) && _workspace.PaletteThreads().Any(t => t.ProjectId == project.Id),
                    Kind: 2) { OpensPicker = new(SwitchConversation: true, Project: project) };
            }).ToArray();
    }

    private WorkspacePaletteItem[] ThreadChoices(ProjectOption project)
    {
        _displayQuery = new ThreadSearchQuery(_renderedQuery);
        if (!_workspace.IsPaletteProject(project)) return [];
        var items = _workspace.PaletteThreads().Where(t => t.ProjectId == project.Id).Select(thread =>
        {
            var branch = _workspace.PaletteBranchTerm(thread);
            return new WorkspacePaletteItem(thread.Title, UiText.T("会话"), "", null,
                () => _ = _workspace.OpenPaletteProjectThreadAsync(project, thread),
                () => _workspace.IsPaletteProject(project) && ReferenceEquals(_workspace.FindPaletteThread(thread.ThreadId), thread),
                Detail: branch, Kind: 1, LastActivity: thread.LastActivityAt,
                IsPinned: thread.IsPinned, IsSettled: thread.IsSettled)
            { ThreadId = thread.ThreadId, BranchTerm = branch };
        });
        return RankItems(items, _displayQuery);
    }

    private void GoBack()
    {
        if (Composing || !_parents.TryPop(out var parent)) return;
        _picker = parent.Picker;
        ShowQuery(parent.Query);
    }

    private void ShowQuery(string value)
    {
        _back.IsVisible = _parents.Count != 0;
        _heading.Text = _picker switch
        {
            null => Title,
            { Project: { } project } => project.Name,
            { SwitchConversation: true } => UiText.T("按项目切换会话…"),
            _ => UiText.T("在项目中新建会话…")
        };
        _query.PlaceholderText = UiText.T(_picker switch
        {
            null => "搜索命令…",
            { Project: not null } => "搜索此项目的会话…",
            _ => "搜索本地项目…"
        });
        AutomationProperties.SetName(_query, UiText.T(_picker is null ? "搜索命令" :
            _picker.Project is null ? "选择项目" : "搜索会话"));
        _query.Text = value;
        _query.Focus();
        _query.SelectionStart = _query.SelectionEnd = _query.CaretIndex = value.Length;
        Refresh();
    }

    internal static WorkspacePaletteItem[] RankQuery(IEnumerable<WorkspacePaletteItem> catalog,
        IEnumerable<WorkspacePaletteItem> workspace, string rawQuery, out ThreadSearchQuery query) =>
        RankQueryCore(catalog, workspace, rawQuery, out query, []);

    private static WorkspacePaletteItem[] RankQueryCore(IEnumerable<WorkspacePaletteItem> catalog,
        IEnumerable<WorkspacePaletteItem> workspace, string rawQuery, out ThreadSearchQuery query,
        IReadOnlyList<PaletteThreadPick> picks, ILookup<SemanticRank, string>? openingOrder = null,
        Dictionary<string, SemanticRank>? displayRanks = null)
    {
        var actionsOnly = rawQuery.StartsWith('>');
        // Count the raw input, including an action prefix, against the
        // same control bound. Never rank a clipped prefix.
        query = new ThreadSearchQuery(actionsOnly && rawQuery.Length <= ThreadSearchQuery.MaximumLength
            ? rawQuery[1..] : rawQuery);
        // The same stripped query drives the matcher and visible highlight spans.
        var candidates = actionsOnly ? catalog.Where(item => item.Kind == 0)
            : query.HasPaletteTerms ? catalog.Concat(workspace) : catalog;
        return RankItemsWithPicks(candidates, query, picks, openingOrder, displayRanks);
    }

    internal static WorkspacePaletteItem[] RankItems(IEnumerable<WorkspacePaletteItem> catalog, ThreadSearchQuery query) =>
        RankItemsWithPicks(catalog, query, []);

    private static WorkspacePaletteItem[] RankItemsWithPicks(IEnumerable<WorkspacePaletteItem> catalog, ThreadSearchQuery query,
        IReadOnlyList<PaletteThreadPick> picks, ILookup<SemanticRank, string>? openingOrder = null,
        Dictionary<string, SemanticRank>? displayRanks = null)
    {
        if (!query.IsPaletteQueryWithinLimit) return [];
        var key = query.PalettePickKey;
        var now = DateTimeOffset.UtcNow;
        var opens = picks.Where(pick => key.Length >= 3 && pick.HasOpenScore(now))
            .GroupBy(pick => pick.ThreadId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var matching = key.Length == 0 ? Array.Empty<PaletteThreadPick>() : picks
            .Where(pick => pick.Query == key || key.Length >= 3 && pick.Query.StartsWith(key, StringComparison.Ordinal))
            .GroupBy(pick => pick.ThreadId, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(pick => pick.Query == key).ThenByDescending(pick => pick.At).First())
            .ToArray();
        var preferred = matching.ToDictionary(pick => pick.ThreadId, StringComparer.Ordinal);
        var scored = catalog.Where(item => item.Kind != 0 || item.CanRun)
            .Select(item => (item, score: Score(item, query)));
        if (query.CanUsePaletteTitleTypo)
        {
            var evaluated = scored.ToArray();
            scored = evaluated;
            // Ordinary results, even a weak metadata match or a command,
            // always win. Only existing eligible thread titles can receive
            // this bounded fallback; it is not a strong-title pick score.
            if (evaluated.Length <= 4096 && evaluated.All(value => value.score < 0))
                scored = evaluated.Where(value => value.item.Kind == 1 && value.item.ThreadId is not null &&
                    query.IsPaletteTitleTypo(value.item.Label) && value.item.CanRun)
                    .Select(value => (value.item, score: 1));
        }
        var rankedItems = scored.Where(value => value.score >= 0)
            .GroupBy(value => value.item.Kind)
            .OrderByDescending(group => group.Max(value => value.score))
            .SelectMany(group =>
            {
                var hasPick = group.Key == 1 && group.Any(value => PickOf(value) is not null);
                var ranked = hasPick ? group
                    .OrderByDescending(value => value.score >= 16)
                    .ThenByDescending(value => PickOf(value) is { } exact && exact.Query == key ? exact.At : DateTimeOffset.MinValue)
                    .ThenByDescending(value => query.IsPaletteWholeName(value.item.Label))
                    .ThenByDescending(value => PickOf(value)?.At ?? DateTimeOffset.MinValue)
                    .ThenByDescending(value => value.score)
                    : group.OrderByDescending(value => value.score);
                var ordered = ranked.ThenByDescending(value => value.item.IsPinned).ThenBy(value => value.item.IsSettled);
                HashSet<int>? boosted = null;
                if (group.Key == 1 && opens.Count != 0)
                {
                    // Odd scores are title wins; branch/project-only and linked PR matches stay out.
                    var eligible = group.Where(value => StrongTitleTier(value.score))
                        .GroupBy(value => value.score)
                        .Where(tie => !tie.Any(value => value.item.MatchesLinkedPullRequest) &&
                            tie.Any(value => value.item.ThreadId is { } id && opens.ContainsKey(id)))
                        .Select(tie => tie.Key).ToHashSet();
                    if (eligible.Count != 0)
                    {
                        boosted = eligible;
                        ordered = ordered.ThenByDescending(TitleBoost);
                    }
                }

                double? TitleBoost((WorkspacePaletteItem item, int score) value) =>
                    boosted?.Contains(value.score) == true && value.item.ThreadId is { } id
                        ? query.ScorePaletteTitle(value.item.Label, value.item.LastActivity, now,
                            opens.GetValueOrDefault(id), value.item.IsPinned, value.item.IsSettled) : null;

                SemanticRank SemanticOf((WorkspacePaletteItem item, int score) value) => new(
                    group.Key, value.score,
                    hasPick && PickOf(value) is { } exact && exact.Query == key ? exact.At : DateTimeOffset.MinValue,
                    hasPick && query.IsPaletteWholeName(value.item.Label),
                    hasPick ? PickOf(value)?.At ?? DateTimeOffset.MinValue : DateTimeOffset.MinValue);

                var initial = ordered.ThenByDescending(value => value.item.LastActivity);
                // The historical title affinity score incorporates time and
                // lifecycle. Keep its existing precedence instead of freezing
                // a floating-point-derived tie or changing that ranking model.
                if (boosted is not null) return initial.Take(50);
                if (openingOrder is null) return initial.Take(50).Select(Remember);

                (WorkspacePaletteItem item, int score) Remember((WorkspacePaletteItem item, int score) value)
                {
                    if (displayRanks is not null) displayRanks[value.item.StableId] = SemanticOf(value);
                    return value;
                }

                // For a live refresh, replay the normal order between exact
                // semantic buckets. Pin, settled, and recency only break ties
                // for fresh IDs inside those buckets.
                var semantic = hasPick ? group
                    .OrderByDescending(value => value.score >= 16)
                    .ThenByDescending(value => PickOf(value) is { } exact && exact.Query == key ? exact.At : DateTimeOffset.MinValue)
                    .ThenByDescending(value => query.IsPaletteWholeName(value.item.Label))
                    .ThenByDescending(value => PickOf(value)?.At ?? DateTimeOffset.MinValue)
                    .ThenByDescending(value => value.score)
                    : group.OrderByDescending(value => value.score);
                return semantic
                    .GroupBy(SemanticOf)
                    .SelectMany(tie =>
                    {
                        var openingIds = openingOrder[tie.Key].ToArray();
                        var knownIds = openingIds.ToHashSet(StringComparer.Ordinal);
                        var candidates = tie.OrderByDescending(value => value.item.IsPinned)
                            .ThenBy(value => value.item.IsSettled).ThenByDescending(value => value.item.LastActivity)
                            .Where((value, index) => index < 50 || knownIds.Contains(value.item.StableId)).ToArray();
                        return PaletteOpeningOrder.Keep(candidates, openingIds, value => value.item.StableId);
                    })
                    .Take(50).Select(Remember);
            })
            .Select(value => value.item).ToArray();

        // Preserve the already-admitted group/rank/cap and query-pick
        // precedence. Only the displayed order of adjacent ordinary local
        // thread results can change; original score and pick receipts remain
        // exactly the same, including title-open score eligibility.
        if (preferred.Count == 0)
            PreferCompleteJoinedTitle(rankedItems, query);
        // The initial root query may demote an untouched automation only
        // inside already-admitted ordinary equal-score title rows. Keep
        // explicit picks, affinity and the same-query opening order intact.
        if (openingOrder is null && preferred.Count == 0 && opens.Count == 0)
            DemoteUntouchedAutomation(rankedItems, query);
        return rankedItems;

        PaletteThreadPick? PickOf((WorkspacePaletteItem item, int score) value) =>
            query.ScorePaletteTerm(value.item.Label) >= 8 && value.item.ThreadId is { } id ? preferred.GetValueOrDefault(id) : null;
    }

    private static void PreferCompleteJoinedTitle(WorkspacePaletteItem[] rows, ThreadSearchQuery query)
    {
        if (!query.CanUsePaletteTitleTypo) return;
        for (var index = 1; index < rows.Length; index++)
        {
            var item = rows[index];
            if (!query.IsPaletteJoinedWholeTitlePrefix(item.Label) || !Ordinary(item)) continue;
            var first = index;
            while (first > 0 && MetadataOnly(rows[first - 1]))
                first--;
            if (first == index) continue;
            Array.Copy(rows, first, rows, first + 1, index - first);
            rows[first] = item;
        }

        bool MetadataOnly(WorkspacePaletteItem item) => Ordinary(item) &&
            query.ScorePaletteTerm(item.Label) < 0 &&
            (query.IsPaletteWholeName(item.Keywords) || query.IsPaletteWholeName(item.BranchTerm));

        static bool Ordinary(WorkspacePaletteItem item) => item is { Kind: 1, ThreadId: not null,
            MatchesLinkedPullRequest: false, MessageRank: null, IsPinned: false, IsSettled: false } &&
            item.JoinedTitleDisplayOrderOwner?.Invoke() == true;
    }

    private static void DemoteUntouchedAutomation(WorkspacePaletteItem[] rows, ThreadSearchQuery query)
    {
        if (query.LiteralQuery.Length is < 3 or > 32 || !query.LiteralQuery.All(char.IsAsciiLetter))
            return;
        // Right-to-left adjacent swaps keep the order among ordinary peers
        // and among untouched automations. Every different or unavailable
        // row is a barrier; the original group, score and cap are untouched.
        for (var index = rows.Length - 2; index >= 0; index--)
        {
            var item = rows[index];
            if (item.IsSettled || Eligible(item) != true) continue;
            var at = index;
            while (at + 1 < rows.Length && Eligible(rows[at + 1]) == false)
            {
                rows[at] = rows[at + 1];
                rows[++at] = item;
            }
        }

        bool? Eligible(WorkspacePaletteItem item) =>
            item is { Kind: 1, ThreadId: not null, IsPinned: false,
                MatchesLinkedPullRequest: false, MessageRank: null } &&
            query.ScorePaletteTerm(item.Label) == 14 && Score(item, query) == 29 &&
            item.CanRun ? item.UntouchedAutomationDisplayOwner?.Invoke() : null;
    }

    private static bool StrongTitleTier(int score) => score >= 17 && score % 2 == 1;

    private static int Score(WorkspacePaletteItem item, ThreadSearchQuery query)
    {
        if (item.Kind == 1 && item.MatchesLinkedPullRequest) return 33;
        var label = query.ScorePaletteTerm(item.Label);
        if (!query.HasPaletteTerms) return label;
        var secondary = Math.Max(query.ScorePaletteTerm(item.Keywords), query.ScorePaletteTerm(item.Category));
        if (item.Kind == 1)
            secondary = Math.Max(secondary, Math.Max(query.ScorePaletteTerm(item.BranchTerm),
                query.ScorePaletteThreadFields(item.Label, item.Keywords, item.BranchTerm)));
        // Prefer the displayed title only at equal match quality. A title
        // prefix must not hide a command's exact keyword or a whole thread word.
        return secondary > label ? secondary * 2 : label >= 0 ? label * 2 + 1 : -1;
    }

    private IEnumerable<WorkspacePaletteItem> WorkspaceResults(IReadOnlyList<ThreadRecord>? recentThreads = null)
    {
        var query = new ThreadSearchQuery(_query.Text ?? "");
        var links = recentThreads is null ? _workspace.PalettePullRequestThreads(query.LiteralQuery) : null;
        // This lookup is presentation only. It does not add a candidate,
        // read a checkout, expose a historical machine label, or affect rank.
        var registered = _workspace.Projects.GroupBy(project => project.Id, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).Select(group => group.Single())
            .Where(project => !project.IsArchived && !project.IsRemote)
            .ToDictionary(project => project.Id, StringComparer.Ordinal);
        foreach (var thread in recentThreads ?? _workspace.PaletteThreads())
        {
            var recentOwner = registered.GetValueOrDefault(thread.ProjectId);
            var id = thread.ThreadId;
            var linked = links?.Contains(id) == true;
            var title = thread.Title;
            var branch = _workspace.PaletteBranchTerm(thread);
            WorkspacePaletteItem? row = null;
            row = new(title, UiText.T("会话"), ScratchProjectIdentity.PaletteProjectTerm(thread.ProjectId, thread.ProjectName), null,
                () =>
                {
                    if (recentThreads is not null)
                    {
                        // Blank recents are explicit destinations, not a
                        // remembered search query or a new ranking receipt.
                        _ = _workspace.OpenPaletteRecentThreadAsync(thread, recentOwner);
                        return;
                    }
                    if (linked && _workspace.PalettePullRequestThreads(query.LiteralQuery)?.Contains(id) != true) return;
                    // Keep the v1 pick, but do not count a stronger branch/project match as a title open.
                    var titleWins = !linked && row is not null && StrongTitleTier(Score(row, query));
                    var origin = new PalettePickOrigin(id, thread.ProjectId, thread.ProjectName, title, branch, titleWins);
                    _ = _workspace.OpenPaletteThreadFromQueryAsync(origin, linked ? null : query);
                },
                () => recentThreads is null ? _workspace.FindPaletteThread(id) is not null :
                    _workspace.IsPaletteRecentThreadCurrent(thread, recentOwner), Kind: 1, LastActivity: thread.LastActivityAt,
                IsPinned: thread.IsPinned, IsSettled: thread.IsSettled)
                {
                    BranchTerm = branch, ThreadId = id, MatchesLinkedPullRequest = linked, StableId = $"thread:{id}",
                    LocalThreadContext = LocalThreadContext(recentOwner),
                    JoinedTitleDisplayOrderOwner = recentThreads is null && recentOwner is not null
                        ? () => _workspace.AllowsPaletteJoinedTitleDisplayOrder(thread) : null,
                    UntouchedAutomationDisplayOwner = recentThreads is null && recentOwner is not null
                        ? () => _workspace.PaletteUntouchedAutomationDisplayOwner(thread) : null
                };
            yield return row;
        }
        if (recentThreads is not null) yield break;
        foreach (var project in _workspace.Projects.Where(project => !project.IsArchived && !project.IsRemote &&
            project.Id != ScratchProjectIdentity.Id))
        {
            var path = ThreadSearchQuery.ProjectSearchPathTerm(project.Location);
            bool Available() => _workspace.Projects.Contains(project) && !project.IsArchived && !project.IsRemote;
            yield return new(project.Name, UiText.T("项目"), path, null, () =>
            {
                if (Available()) _ = _workspace.OpenPaletteProjectResultAsync(project);
            }, Available, LocalProjectDetail(project.Location), Kind: 2) { StableId = $"project:{project.Id}" };
            var settings = UiText.T("项目设置");
            yield return new($"{settings}: {project.Name}", settings, $"project settings {project.Name}", null, () =>
            {
                if (Available()) _workspace.OpenProjectSettings(project);
            }, Available, path, Kind: 2) { StableId = $"project-settings:{project.Id}" };
        }
    }

    private static string? LocalThreadContext(ProjectOption? project)
    {
        if (project is null) return null;
        var local = UiText.T("本机");
        if (project.Id == ScratchProjectIdentity.Id) return local;
        var title = project.Name;
        // Fail closed to the proven local label for unsuitable display text.
        // Do not normalize names or incorporate this subtitle in Keywords.
        if (title.Length is < 1 or > 128 || title.AsSpan().Trim().Length != title.Length) return local;
        var remaining = title.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (System.Text.Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) !=
                    System.Buffers.OperationStatus.Done || rune == System.Text.Rune.ReplacementChar ||
                System.Text.Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control or
                    System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or
                    System.Globalization.UnicodeCategory.ParagraphSeparator)
                return local;
            remaining = remaining[consumed..];
        }
        return $"{title} · {local}";
    }

    // This detail is intentionally not a search term. Registered local
    // project locations are displayed literally only if they are plain paths.
    private static string? LocalProjectDetail(string? path)
    {
        if (path is null || path.Length is < 2 or > 1024 || path.AsSpan().Trim().Length != path.Length) return null;
        for (var i = 0; i < path.Length;)
        {
            if (System.Text.Rune.DecodeFromUtf16(path.AsSpan(i), out var rune, out var length) !=
                    System.Buffers.OperationStatus.Done ||
                System.Text.Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control or
                    System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or
                    System.Globalization.UnicodeCategory.ParagraphSeparator)
                return null;
            i += length;
        }

        var drive = path.Length >= 4 && char.IsAsciiLetter(path[0]) &&
            path[1] == ':' && path[2] is ('/' or '\\');
        var posix = path[0] == '/' && path[1] is not ('/' or '\\') && !path.Contains('\\');
        if (!drive && !posix) return null;
        var tail = path[(drive ? 3 : 1)..];
        if (tail.Contains(':') || tail.Split(['/', '\\'], StringSplitOptions.None).Any(part => part is "" or "." or ".."))
            return null;
        return path;
    }

    private bool Composing => _query.GetVisualDescendants().OfType<TextPresenter>()
        .Any(presenter => presenter.PreeditText is { Length: > 0 });

    // An opening key-down is delivered to the owner; the same held key
    // may repeat in the newly activated modal. It is not a second command.
    internal void TrackOpeningShortcut(KeyEventArgs e) =>
        _heldOpeningShortcut = (e.Key, e.PhysicalKey);

    private bool IsOpeningKey(KeyEventArgs e) => _heldOpeningShortcut is { } held &&
        (held.Physical != PhysicalKey.None && e.PhysicalKey != PhysicalKey.None
            ? held.Physical == e.PhysicalKey
            : held.Key == e.Key);

    private static bool IsBackspaceKey(KeyEventArgs e) =>
        e.Key == Key.Back || e.PhysicalKey == PhysicalKey.Backspace;

    private void ResetBackspaceHold() => (_backspaceDown, _backspaceClaimed) = (false, false);

    private void HandlePaletteKeys(object? sender, KeyEventArgs e)
    {
        // Observe even ordinary deletion and IME/modified downs while the
        // query owns focus. One held deletion must not pop after erasing its
        // final character. A claimed pop cannot edit the restored parent.
        if (_intent == PaletteIntent.Command && _query.IsKeyboardFocusWithin && IsBackspaceKey(e))
        {
            var fresh = !_backspaceDown;
            _backspaceDown = true;
            if (e.Handled || e.Key is Key.ImeProcessed or Key.DeadCharProcessed || Composing) return;
            if (IsOpeningKey(e))
            {
                e.Handled = true;
                return;
            }
            if (e.Key != Key.Back) return;
            if (_backspaceClaimed)
            {
                e.Handled = true;
                return;
            }
            if (fresh && e.KeyModifiers == KeyModifiers.None && IsVisible && _query.IsEffectivelyVisible &&
                _picker is not null && _parents.Count != 0 && string.IsNullOrEmpty(_query.Text))
            {
                _backspaceClaimed = true;
                e.Handled = true;
                GoBack();
            }
            return;
        }
        if (e.Key is Key.ImeProcessed or Key.DeadCharProcessed || Composing) return;
        if (IsOpeningKey(e))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.P && e.KeyModifiers == _primary &&
            (_query.IsKeyboardFocusWithin || _items.IsKeyboardFocusWithin) &&
            _intent != PaletteIntent.AddProject &&
            !(_workspace.Settings.HasCustomPaletteShortcut && _workspace.Settings.MatchesPaletteShortcut(e)))
        {
            e.Handled = true;
            if (!_fileChordDown)
            {
                _fileChordDown = true;
                if (_intent == PaletteIntent.Files) Close();
                else SwitchToFiles();
            }
            return;
        }
        if (_intent == PaletteIntent.AddProject)
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                !_modeContent.GetVisualDescendants().OfType<TextPresenter>()
                .Any(p => p.PreeditText is { Length: > 0 }))
            {
                e.Handled = true;
                Close();
            }
            return;
        }
        if (_picker is { Project: null } && e.KeyModifiers == _primary && e.Key is >= Key.D1 and <= Key.D9 &&
            (_query.IsKeyboardFocusWithin || _items.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            var index = e.Key - Key.D1;
            if (index < _items.ItemCount) Choose(_items.Items[index] as WorkspacePaletteItem);
        }
        else if (_picker is not null && _parents.Count != 0 && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            GoBack();
        }
        else if (e.Key == Key.Escape || e.Key == Key.P && e.KeyModifiers == (_primary | KeyModifiers.Shift))
        {
            e.Handled = true;
            Close();
        }
        else if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            if (_items.ItemCount == 0) return;
            var count = _items.ItemCount;
            _items.SelectedIndex = _items.SelectedIndex < 0 ? (e.Key == Key.Down ? 0 : count - 1) :
                (_items.SelectedIndex + (e.Key == Key.Down ? 1 : -1) + count) % count;
            _items.ScrollIntoView(_items.SelectedIndex);
        }
        else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Enter &&
            (_query.IsKeyboardFocusWithin || _items.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            Choose(_items.SelectedItem as WorkspacePaletteItem);
        }
    }

    private void InvokePointer(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(_pressedPointer, e.Pointer) || e.InitialPressMouseButton != MouseButton.Left) return;
        var pressed = _pressedItem;
        var pressedRow = _pressedRow;
        var pressedVisit = _pressedVisit;
        RetirePointerRelease(e);
        if (pressedVisit != _modeVisit || e.Source is not Visual visual) return;
        var row = visual as ListBoxItem ?? visual.FindAncestorOfType<ListBoxItem>();
        // Asynchronous message ranking can move or recycle a row between
        // press and release. Never execute the row now under that pointer
        // unless it is still the exact item and container that were pressed.
        if (row is not { DataContext: WorkspacePaletteItem item } ||
            !ReferenceEquals(item, pressed) || !ReferenceEquals(row, pressedRow) || !_items.IsVisualAncestorOf(row) ||
            !new Rect(row.Bounds.Size).Contains(e.GetPosition(row))) return;
        e.Handled = true;
        Choose(item);
    }

    private void Choose(WorkspacePaletteItem? item)
    {
        if (Composing || _renderedQuery != (_query.Text ?? "") || item?.CanRun != true ||
            !_items.Items.Cast<object>().Any(current => ReferenceEquals(current, item))) return;
        if (item.OpensFiles)
        {
            if (_intent == PaletteIntent.Command && _picker is null) SwitchToFiles();
            return;
        }
        if (item.OpensPicker is { } next)
        {
            _parents.Push((_picker, _renderedQuery));
            _picker = next;
            ShowQuery("");
        }
        else
        {
            if (_intent == PaletteIntent.Files)
            {
                _committedFiles = _files;
                _files = null;
            }
            Close(item);
        }
    }

    private static IReadOnlyList<WorkspacePaletteItem> BuildCatalog(MainWindowViewModel ws, Action? openLocalWorkflow, Action? openScratch)
    {
        var commands = new List<WorkspacePaletteItem>();
        void Add(string label, string category, ICommand command, string englishKeywords, string? shortcut = null,
            Func<bool>? available = null) => commands.Add(new(UiText.T(label), UiText.T(category),
                label + " " + englishKeywords, shortcut, () => command.Execute(null),
                () => command.CanExecute(null) && (available?.Invoke() != false)));

        Add("搜索会话", "会话", ws.OpenSearchCommand, "search find threads conversations", ws.SearchShortcut);
        Add("新建会话", "会话", ws.OpenConversationStartCommand, "new conversation thread", ws.ShortcutModifier + "N");
        commands.Add(new(UiText.T("新建无项目会话"), UiText.T("会话"),
            "新建无项目会话 new thread without project no project scratch chat none", ws.ShortcutModifier + "Alt+N",
            openScratch ?? (() => _ = ws.OpenScratchConversationAsync()), () => ws.CanOpenScratchConversation));
        commands.Add(new(UiText.T("在项目中新建会话…"), UiText.T("会话"), "在项目中新建会话 new thread in project new conversation in",
            null, static () => { }, () => ws.NewThreadProjectOptions.Any(ws.CanOpenPaletteDraft)) { OpensPicker = new(SwitchConversation: false) });
        commands.Add(new(UiText.T("按项目切换会话…"), UiText.T("会话"), "按项目切换会话 switch thread by project switch conversation",
            null, static () => { }, ws.HasSwitchablePaletteThreads)
            { OpensPicker = new(SwitchConversation: true) });
        Add("在会话中查找", "会话", ws.OpenThreadFindCommand, "find current message", ws.ShortcutModifier + "F",
            () => ws.ActiveThread is not null);
        Add("会话详情", "显示", ws.ToggleThreadDetailsCommand, "inspect thread details", available: () => ws.ActiveThread is not null);
        Add("选择模型", "对话", ws.ToggleModelPickerCommand, "models provider");
        AddEffortStep(-1, "上一档推理强度", "decrease effort previous reasoning level");
        AddEffortStep(1, "下一档推理强度", "increase effort next reasoning level");
        Add("添加项目", "项目", ws.OpenAddProjectCommand, "add project workspace");
        Add("侧边栏", "显示", ws.ToggleSidebarCommand, "toggle sidebar");
        Add("右侧检查器", "显示", ws.ToggleRightPanelCommand, "inspector toggle panel");
        Add("终端", "显示", ws.ToggleTerminalCommand, "terminal toggle shell", available: () => ws.ActiveThread is not null);
        if (ws.CaptureRetainedInspectorSplit() is { } split)
            commands.Add(new(UiText.T("显示第二个终端窗格"), UiText.T("显示"),
                "显示第二个终端窗格 show second terminal pane reveal inspector split", null,
                () => _ = ws.RevealRetainedInspectorSplitAsync(split), () => ws.CanRevealRetainedInspectorSplit(split)));

        if (openLocalWorkflow is not null)
            commands.Add(new(UiText.T("本地工作流"), UiText.T("工具"), "local workflow editor", null, openLocalWorkflow));

        foreach (var page in ws.Settings.CurrentPages)
        {
            var settingsLabel = UiText.T("设置");
            var title = UiText.IsEnglish ? $"{settingsLabel}: {page.Heading}" : $"{settingsLabel}：{page.Heading}";
            commands.Add(new(title, settingsLabel, $"{page.Label} {page.Name} settings preferences", null, () =>
            {
                ws.Settings.OpenPage(page.Name);
                ws.IsSettingsOpen = true;
            }));
        }
        // Keep existing catalog indices stable and reuse the physical Mod+P mode,
        // including its loaded-local-only snapshot and explicit selection guard.
        commands.Add(new(UiText.T("转到文件"), UiText.T("文件"),
            "转到文件 go to file open file file picker find file quick open", ws.ShortcutModifier + "P", static () => { })
            { OpensFiles = true });
        AddWorkspaceFocus(1, "聚焦下一个工作区区域", "focus next workspace area", "F6");
        AddWorkspaceFocus(-1, "聚焦上一个工作区区域", "focus previous workspace area", "Shift+F6");
        return commands;

        void AddWorkspaceFocus(int direction, string label, string keywords, string shortcut) =>
            commands.Add(new(UiText.T(label), UiText.T("显示"), label + " " + keywords +
                " accessibility navigation focus F6", shortcut, static () => { })
                { WorkspaceFocusDirection = direction });

        void AddEffortStep(int direction, string label, string keywords)
        {
            if (ws.CreateEffortStep(direction) is not { } command) return;
            commands.Add(new(UiText.T(label), UiText.T("对话"), label + " " + keywords, null,
                () => command.Execute(null), () => command.CanExecute(null)) { RestorePreviousFocus = true });
        }
    }
}
