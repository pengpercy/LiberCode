using LiberCode.Core.Terminal;
using LiberCode.Core.Projects;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Integrations;

namespace LiberCode.ViewModels;

public sealed record InspectorTab(string Id, string Label, string Icon, bool IsSelected);
public sealed record InspectorFileLine(int Number, string Text, bool IsTarget);

public sealed partial class MainWindowViewModel
{
    public static readonly (string Id, string Label, string Icon)[] Surfaces =
    [
        ("Preview", "浏览器", "GlobeIcon"), ("Terminal", "终端", "TerminalIcon"),
        ("Files", "文件", "SettingsFilesIcon"), ("Diff", "差异", "FileDiffIcon"),
        ("PR", "PR", "GitPullRequestIcon"), ("Linked", "已关联项", "LinkIcon"),
        ("Issue", "议题", "IssueIcon"),
        ("GitLab", "GitLab", "GitPullRequestIcon"),
        ("Devices", "设备", "SettingsDevicesIcon"), ("Side Thread", "侧聊", "ChatIcon")
    ];

    private readonly List<string> _panelOrder = [];
    public ObservableCollection<InspectorTab> InspectorTabs { get; } = [];
    public ObservableCollection<InlineFileReference> OpenFiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SideThreadTitle), nameof(SideThreadPreview), nameof(SideThreadProvider), nameof(SideThreadMeta), nameof(SideModelTriggerLabel),
        nameof(PreviewSideTurns), nameof(CanOpenPreviewSideThread), nameof(HasSideApproval), nameof(SideApproval), nameof(HasSideAgentParent),
        nameof(SideConversationStatus), nameof(SideConversationStatusDriver), nameof(IsSideReplyAvailable))]
    private ThreadRecord? _sideThread;

    [ObservableProperty]
    private string _previewFeedback = "";

    [ObservableProperty]
    private string _selectedDevice = "Desktop";

    [ObservableProperty]
    private bool _showPullRequestChecks;

    public IReadOnlyList<string> DevicePresets { get; } = ["Desktop", "iPhone 17 Pro", "Pixel 9"];

    public bool IsInspectorTerminal => ActiveRightPanelTab == "Terminal";
    public bool IsPullRequestTab => ActiveRightPanelTab == "PR";
    public bool IsLinkedItemsTab => ActiveRightPanelTab == "Linked";
    public bool IsDevicesTab => ActiveRightPanelTab == "Devices";
    public bool HasMediaPreview => IsStaticPreview ? ActiveInspectorFile?.FileTypeBadge == "PNG" : InspectorImage is not null;

    private readonly GitHubSourceControlService _inspectorGitHub = new();

    [ObservableProperty]
    private IReadOnlyList<PullRequestSummary> _inspectorPullRequests = [];

    [ObservableProperty]
    private IReadOnlyList<IssueSummary> _inspectorLinkedIssues = [];

    [ObservableProperty]
    private string _inspectorGitHubStatus = "";

    private void RefreshLiveInspector()
    {
        RevalidateRecordedEdit();
        RefreshWorkspaceTextCreationScope();
        RefreshGitLabScope();
        if (IsStaticPreview) return;
        ResetDiffHunkPanel();
        var request = ++_workspaceRequest;
        var root = InspectorWorkingDirectory;
        if (_diffProjectionScope is { } diffScope &&
            (ComposerContextId != diffScope.Conversation || !ProjectWorkspace.PathComparer.Equals(root, diffScope.Directory) ||
                CurrentProject?.IsRemote == true))
            _dormantDiffRows.Clear();
        RefreshRichPullRequestScope(root);
        RefreshConversationIssueScope();
        if (IsGitLabTab || (IsDiffTab && !IsRightPanelOpen)) return;
        if (CurrentProject?.IsRemote == true)
        {
            StopStructuredDiff();
            IsDiffLoading = false;
            ActiveInspectorFile = null;
            _liveFiles = [];
            _liveDiffLines = [];
            InspectorDiffFiles.Clear();
            UpdateDiffTestFileVisibility();
            InspectorPullRequests = [];
            InspectorLinkedIssues = [];
            OnPropertyChanged(nameof(InspectorFiles));
            OnPropertyChanged(nameof(InspectorFolders));
            OnPropertyChanged(nameof(InspectorDiffLines));
            InspectorWorkspaceStatus = UiText.T("此项目位于 SSH 设备。可用 @ 浏览远程项目文件。");
            InspectorGitHubStatus = InspectorWorkspaceStatus;
            return;
        }
        var surface = ActiveRightPanelTab;
        if (surface == "Files")
        {
            EnsureFileTreeLoaded();
        }
        else if (surface == "Diff")
        {
            InspectorWorkspaceStatus = "正在读取工作区改动…";
            QueueStructuredDiff(root, request);
        }
        else if (surface is "PR" or "Linked")
        {
            InspectorGitHubStatus = "正在读取 GitHub…";
            _ = Task.Run(() => LoadRichGitHubInspectorAsync(root, surface, request));
        }
    }

    private async Task LoadGitHubInspectorAsync(string root, string surface, int request)
    {
        IReadOnlyList<PullRequestSummary> pullRequests = [];
        IReadOnlyList<IssueSummary> issues = [];
        string? status;
        try
        {
            if (surface == "PR")
            {
                (pullRequests, status) = await _inspectorGitHub.GetOpenPullRequestsAsync(root);
                if (pullRequests.Count == 0) status ??= "此仓库没有打开的拉取请求。";
            }
            else
            {
                (issues, status) = await _inspectorGitHub.GetOpenIssuesAsync(root);
                if (issues.Count == 0) status ??= "此仓库没有打开的 Issue。";
            }
        }
        catch (Exception error)
        {
            status = error.Message;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (request != _workspaceRequest) return;
            InspectorPullRequests = pullRequests;
            InspectorLinkedIssues = issues;
            InspectorGitHubStatus = status is null ? "" : UiText.T(status);
        });
    }

    public IReadOnlyList<ChatTurnRecord> PreviewSideTurns => IsImportedPreview ? SideThread?.Turns ?? [] : [];

    public string SideThreadTitle => UiText.T(CurrentSideThread?.Title ?? "侧聊");
    public string SideThreadPreview
    {
        get
        {
            if (SideLiveTurn is { } live) return live.StreamingText;
            return CurrentSideThread?.Turns.LastOrDefault()?.AssistantMarkdown ?? "";
        }
    }
    public ProviderDriverKind? SideThreadProvider => CurrentSideThread?.Selection.Driver;
    public string SideThreadMeta => CurrentSideThread is { } thread ? $"{thread.ProjectName} · {thread.Selection.ModelId}" : "";

    public IReadOnlyList<InspectorFileLine> InspectorFileLines
    {
        get
        {
            var target = ActiveInspectorFile?.LineRange?.TrimStart('L') ?? "";
            var end = target.IndexOfAny(['–', '-', ':']);
            if (end >= 0)
                target = target[..end];

            var lines = InspectorFileText.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return lines.Select(line =>
            {
                var trimmed = line.TrimStart();
                var separator = trimmed.IndexOf(' ');
                if (separator < 0 || !int.TryParse(trimmed.AsSpan(0, separator), out var number))
                    return new InspectorFileLine(0, trimmed, false);
                return new InspectorFileLine(number, trimmed[Math.Min(separator + 2, trimmed.Length)..], target == number.ToString());
            }).ToArray();
        }
    }

    partial void OnIsRightPanelOpenChanged(bool value)
    {
        ++_fileTreeRevealViewEpoch;
        if (!value)
        {
            _keyboardPullRequestListOwner = null;
            SetRecordedReview(null);
        }
        RefreshWorkspaceTextCreationScope();
        if (!value)
        {
            ResetGitLabPanel();
            InvalidateOpenPullRequestLocalBranch();
        }
        else OnPropertyChanged(nameof(ShowsOpenPullRequestLocalBranch));
        if (!IsDiffTab || IsStaticPreview) return;
        if (value)
            RefreshLiveInspector();
        else
        {
            ++_workspaceRequest; // Any already-in-flight result can no longer publish.
            StopStructuredDiff();
            IsDiffLoading = false;
        }
    }

    partial void OnActiveRightPanelTabChanged(string value)
    {
        ++_fileTreeRevealViewEpoch;
        if (value != "PR") _keyboardPullRequestListOwner = null;
        if (value != "Diff") SetRecordedReview(null);
        RefreshWorkspaceTextCreationScope();
        if (value != "Diff")
        {
            StopStructuredDiff();
            IsDiffLoading = false;
        }
        if (value != "Preview") ClearLiveLocalWeb(clearChoices: true);
        if (value != "GitLab") ResetGitLabPanel();
        if (value != "PR") InvalidateOpenPullRequestLocalBranch();
        else OnPropertyChanged(nameof(ShowsOpenPullRequestLocalBranch));
        if (value.Length > 0 && !_panelOrder.Contains(value))
            _panelOrder.Add(value);
        RefreshInspectorTabs();
        RefreshLiveInspector();
    }

    private void RefreshInspectorTabs()
    {
        var rows = _panelOrder.Select(id =>
        {
            var surface = Surfaces.First(item => item.Id == id);
            var label = id == "Terminal" && Terminals.Count > 0
                ? $"{UiText.T(surface.Label)} {Math.Max(1, Terminals.IndexOf(ActiveTerminal!) + 1)}"
                : id == "PR" && SelectedPullRequest is { } pr
                    ? pr.NumberLabel
                    : UiText.T(surface.Label);
            return new InspectorTab(id, label, surface.Icon, id == ActiveRightPanelTab);
        }).ToArray();

        // Metadata refreshes must not reset navigation or invalidate a drag when
        // the visible identities, labels and current selection did not change.
        if (InspectorTabs.SequenceEqual(rows)) return;
        InspectorTabs.Clear();
        foreach (var row in rows) InspectorTabs.Add(row);
        OnPropertyChanged(nameof(CanReopenClosedInspectorTab));
    }

    public void MoveInspectorTab(InspectorTab source, InspectorTab target, bool after)
    {
        var sourceIndex = _panelOrder.IndexOf(source.Id);
        var targetIndex = _panelOrder.IndexOf(target.Id);
        if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex) return;
        var insertion = targetIndex + (after ? 1 : 0) - (sourceIndex < targetIndex ? 1 : 0);
        if (insertion == sourceIndex) return;
        _panelOrder.RemoveAt(sourceIndex);
        _panelOrder.Insert(insertion, source.Id);
        RefreshInspectorTabs();
    }

    [RelayCommand]
    private async Task CloseInspectorTabAsync(InspectorTab tab)
    {
        if (tab.Id == "Files" && IsInspectorTextEditing && ActiveInspectorFile is { } file)
        {
            var scope = CaptureInspectorEditKey();
            if (!await FlushInspectorTextBeforeCloseAsync(file) || CaptureInspectorEditKey() != scope)
                return;
            ResetInspectorTextEdit(keepDraft: false);
        }
        if (!_panelOrder.Contains(tab.Id)) return;
        var owner = LocalPanelOwner;
        var entry = tab.Id switch
        {
            "Files" or "Diff" => tab.Id,
            "Side Thread" when owner is not null && SideThread is { } side && _viewedAgentId is null &&
                LocalHistorySide(owner, side.ThreadId) is { } child && ConfirmHistorySide(owner, child) == true => child.ThreadId,
            _ => null
        };
        CloseInspectorTab(tab);
        if (owner is not null && entry is not null)
            UpdateClosedPanels(owner, entry);
    }

    private void CloseInspectorTab(InspectorTab tab)
    {
        var index = _panelOrder.IndexOf(tab.Id);
        if (index < 0)
            return;
        _panelOrder.RemoveAt(index);
        if (tab.Id != ActiveRightPanelTab)
        {
            RefreshInspectorTabs();
            return;
        }

        // Keep the same visual slot when there's a tab to its right. The
        // predecessor is only used when the removed tab was the final slot.
        ActiveRightPanelTab = _panelOrder.Count == 0 ? "" : _panelOrder[Math.Min(index, _panelOrder.Count - 1)];
        if (_panelOrder.Count == 0 && IsRightPanelOpen)
            ToggleRightPanelCore();
    }

    [RelayCommand]
    private async Task CloseFileAsync(InlineFileReference file)
    {
        if (!OpenFiles.Contains(file) || !await FlushInspectorTextBeforeCloseAsync(file))
            return;
        // Saving can finish after the tab collection has changed.
        var index = OpenFiles.IndexOf(file);
        if (index < 0)
            return;
        OpenFiles.RemoveAt(index);
        if (ActiveInspectorFile?.FullPath == file.FullPath)
            ActiveInspectorFile = OpenFiles.Count == 0 ? null : OpenFiles[Math.Max(0, index - 1)];
        if (ActiveInspectorFile is null)
            IsViewingInspectorFile = false;
    }

    [RelayCommand]
    private void OpenRelatedThread(ThreadRecord thread)
    {
        SelectSideThread(thread);
        SelectInspectorTab("Side Thread");
    }

    private void SelectSideThread(ThreadRecord thread)
    {
        ClearViewedAgent();
        SideThread = thread;
        SideReply = "";
        SideMessageFeedback = "";
    }

    public void ShowInspectorFeedback(string message) => PreviewFeedback = UiText.T(message);

    [RelayCommand]
    private void DockTerminal()
    {
        if (InspectorTabs.FirstOrDefault(tab => tab.Id == "Terminal") is { } tab)
            CloseInspectorTab(tab);
        IsTerminalOpen = true;
        EnsureTerminal();
    }

    private sealed record PendingTerminalWorktree(ProjectActionRoute Owner, CancellationTokenSource Cancellation);
    private PendingTerminalWorktree? _pendingTerminalWorktree;

    private bool TryRestoreTerminalWorktree()
    {
        if (IsStaticPreview || ActiveThread is not { } thread || _archivedThreads.Contains(thread.ThreadId))
            return false;
        var owner = CurrentInteractiveTerminalRoute();
        if (owner.Host is not null) return false;
        // Restore may create the directory before Git has finished checking out
        // its files. Another open must still wait for the in-progress restore.
        if (_pendingTerminalWorktree is { } current && current.Owner.Matches(owner)) return true;
        if (Directory.Exists(owner.Checkout)) return false;
        var target = CaptureThreadWorkspaceTarget(thread);
        if (target is not { Host: null, IsWorktree: true, Path: { } path } ||
            !ProjectWorkspace.PathComparer.Equals(path, owner.Checkout) || PersistentEngine is not { } store)
            return false;
        try
        {
            if (store.ReadManagedWorktree(path) is not { } record || !target.AllowsManagedWorktree(record))
                return false;
        }
        catch (System.Data.Common.DbException)
        {
            ShowInspectorFeedback("无法准备当前会话的工作区。");
            return true;
        }

        _pendingTerminalWorktree?.Cancellation.Cancel();

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        cancellation.CancelAfter(TimeSpan.FromMinutes(3));
        var request = new PendingTerminalWorktree(owner, cancellation);
        _pendingTerminalWorktree = request;
        ActiveTerminal = null;
        _ = RestoreAndOpenTerminalAsync(thread, request);
        return true;
    }

    private async Task RestoreAndOpenTerminalAsync(ThreadRecord thread, PendingTerminalWorktree request)
    {
        try
        {
            await RestoreWorktreeBeforeTurnAsync(thread, request.Cancellation.Token, whenReady: async (target, token) =>
            {
                var terminal = await Dispatcher.UIThread.InvokeAsync<TerminalTab?>(() =>
                {
                    if (!ReferenceEquals(_pendingTerminalWorktree, request) ||
                        !request.Owner.Matches(CurrentInteractiveTerminalRoute()) ||
                        (!IsTerminalOpen && !(IsRightPanelOpen && IsInspectorTerminal)) ||
                        !Directory.Exists(target.Path))
                        return null;
                    var opened = CreateDetachedTerminal(retireWithOwnerDrawer: IsTerminalOpen && !IsInspectorTerminal);
                    ActiveTerminal = opened;
                    return opened;
                }, DispatcherPriority.Normal, token);
                if (terminal is null) return;
                // A restored checkout stays leased until the actual PTY startup
                // finishes. Never hand the shell a different working directory.
                try { await terminal.WaitForStartupAsync(token); }
                catch (TerminalLaunchException) { /* The terminal presents the startup failure. */ }
            });
        }
        catch (OperationCanceledException) when (request.Cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
            or ArgumentException or System.ComponentModel.Win32Exception or System.Data.Common.DbException)
        {
            if (ReferenceEquals(_pendingTerminalWorktree, request) &&
                request.Owner.Matches(CurrentInteractiveTerminalRoute()))
                ShowInspectorFeedback("无法准备当前会话的工作区。");
        }
        finally
        {
            if (ReferenceEquals(_pendingTerminalWorktree, request)) _pendingTerminalWorktree = null;
            request.Cancellation.Dispose();
        }
    }

    private void EnsureTerminal()
    {
        if (TryRestoreTerminalWorktree()) return;
        var host = CurrentProject?.Configuration.RemoteHost;
        bool CanReuse(TerminalTab item) => CanShowActionTerminal(item) &&
            (item.InteractiveRoute is not null || item.RemoteHost == host);

        if (ActiveTerminal is { } active && CanReuse(active)) return;
        if (Terminals.LastOrDefault(CanReuse) is { } matching)
            ActiveTerminal = matching;
        else
            CreateTerminal(retireWithOwnerDrawer: IsTerminalOpen && !IsInspectorTerminal);
    }
}
