using LiberCode.Core.Terminal;
using LiberCode.Core.Projects;
using LiberCode.Core.Preview;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Integrations;

namespace LiberCode.ViewModels;

public sealed record InspectorTab(string Id, string Label, string Icon, bool IsSelected);
public sealed record InspectorFileLine(int Number, string Text, bool IsTarget)
{
    internal int SourceRevision { get; init; }
}

public sealed partial class InspectorOpenFileTab(InlineFileReference file) : ObservableObject
{
    public InlineFileReference File { get; } = file;
    public string Caption => File.FileName;
    public string FullPath => File.FullPath;
    public string AccessibleName =>
        $"{(IsPreview ? UiText.T("临时预览") : UiText.T("文件页签"))}: {FullPath}" +
        (IsSelected ? $", {UiText.T("当前页签")}" : "");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private bool _isSelected;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private bool _isPreview;
}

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
        nameof(SideConversationStatus), nameof(SideConversationStatusDriver), nameof(IsSideReplyAvailable), nameof(SideProviderStatusNotice))]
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
    public bool HasMediaPreview => IsStaticPreview ? ActiveInspectorFile?.FileTypeBadge == "PNG" :
        _inspectorSvgOwner is not null ? IsInspectorSvgImageVisible : InspectorImage is not null;

    private readonly GitHubSourceControlService _inspectorGitHub = new();

    [ObservableProperty]
    private IReadOnlyList<PullRequestSummary> _inspectorPullRequests = [];

    [ObservableProperty]
    private IReadOnlyList<IssueSummary> _inspectorLinkedIssues = [];

    [ObservableProperty]
    private string _inspectorGitHubStatus = "";

    private void RefreshLiveInspector() => _ = RefreshLiveInspectorCore();

    private Task RefreshLiveInspectorCore(PrSeenHeadReload? reload = null)
    {
        if (reload is null)
        {
            if (_prSeenHeadReload is { } old)
            {
                HidePrSeenHeadNotice();
                if (ReferenceEquals(_prSeenHeadReload, old)) SetPrSeenHeadReload(null);
            }
        }
        else if (!CanStartPrSeenHeadReload(reload))
        {
            CompletePrSeenHeadReload(reload, _workspaceRequest, successful: false);
            return Task.CompletedTask;
        }
        RevalidateRecordedEdit();
        RefreshWorkspaceTextCreationScope();
        RefreshGitLabScope();
        if (IsStaticPreview) return Abandon();
        RetireHiddenDiffHunkNotesOutsideOwner();
        ResetDiffHunkPanel();
        if (reload is not null && !CanStartPrSeenHeadReload(reload)) return Abandon();
        var request = ++_workspaceRequest;
        RetireCapturedPatchCounts();
        if (request != _workspaceRequest ||
            reload is not null && !OwnsPrSeenHeadReloadSource(reload, request)) return Abandon();
        // A same-project/thread refresh leaves the ordinary PR list mounted
        // while its read is pending. Its old transient review receipt is
        // already invalid, so retire the visible projection synchronously.
        if (SelectedPullRequest?.ActivityReviewScope is not null)
            RefreshPrActivityCommentGroup();
        if (reload is null) HidePrSeenHeadNotice();
        if (reload is not null && !OwnsPrSeenHeadReloadSource(reload, request)) return Abandon();
        QueueDetailsLinkedPullRequestRefresh();
        var root = InspectorWorkingDirectory;
        if (_diffProjectionScope is { } diffScope &&
            (ComposerContextId != diffScope.Conversation || !ProjectWorkspace.PathComparer.Equals(root, diffScope.Directory) ||
                CurrentProject?.IsRemote == true))
            _dormantDiffRows.Clear();
        RefreshRichPullRequestScope(root);
        if (_closedPullRequestView is { } closed && !OwnsClosedPullRequest(closed))
            SetClosedPullRequestView(null);
        RefreshConversationIssueScope();
        if (reload is not null && !OwnsPrSeenHeadReloadSource(reload, request)) return Abandon();
        if (IsGitLabTab || ((IsDiffTab || IsPullRequestTab) && !IsRightPanelOpen)) return Abandon();
        if (CurrentProject?.IsRemote == true)
        {
            StopStructuredDiff();
            IsDiffLoading = false;
            ActiveInspectorFile = null;
            _liveFiles = [];
            _liveDiffLines = [];
            if (_diffTotalsAreProvisional)
            {
                _diffTotalsAreProvisional = false;
                DiffTotalAddedLabel = "";
                DiffTotalRemovedLabel = "";
            }
            InspectorDiffFiles.Clear();
            UpdateDiffTestFileVisibility();
            InspectorPullRequests = [];
            InspectorLinkedIssues = [];
            OnPropertyChanged(nameof(InspectorFiles));
            OnPropertyChanged(nameof(InspectorFolders));
            OnPropertyChanged(nameof(InspectorDiffLines));
            InspectorWorkspaceStatus = UiText.T("此项目位于 SSH 设备。可用 @ 浏览远程项目文件。");
            InspectorGitHubStatus = InspectorWorkspaceStatus;
            return Abandon();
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
            PullRequestNumberLookupOwner? numberOwner = null;
            if (surface == "PR")
            {
                InvalidatePullRequestNumberLookup();
                numberOwner = CurrentPullRequestNumberLookupOwner();
            }
            var reopening = surface == "PR" ? CaptureReopeningPullRequest(request) : null;
            if (reload is not null && (surface != "PR" || reopening is not null ||
                !OwnsPrSeenHeadReloadSource(reload, request))) return Abandon();
            return Task.Run(() => LoadRichGitHubInspectorForOwnerAsync(root, surface, request, numberOwner, reopening, reload));
        }
        return Abandon();

        Task Abandon()
        {
            CompletePrSeenHeadReload(reload, _workspaceRequest, successful: false);
            return Task.CompletedTask;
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
            // EPUB chapter numbers are synthetic and begin again in each selection.
            var target = _selectedInspectorEpubChapter is { Ordinal: >= 0 }
                ? "" : ActiveInspectorFile?.LineRange?.TrimStart('L') ?? "";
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
                return new InspectorFileLine(number, trimmed[Math.Min(separator + 2, trimmed.Length)..], target == number.ToString()) { SourceRevision = _fileRequest };
            }).ToArray();
        }
    }

    partial void OnIsRightPanelOpenChanged(bool value)
    {
        if (!value) ResetPrSeenHead();
        RefreshPrActivityCommentGroup();
        if (!value) CancelLocalIssueThreadPicker();
        RefreshInspectorSqliteScope();
        RefreshInspectorArchiveRasterScope();
        RefreshInspectorSvgScope();
        RefreshInspectorHtmlScope();
        RefreshInspectorWorkbookScope();
        RefreshInspectorEpubScope();
        ObserveRetainedInspectorSplit();
        ClearClosedOwnedFileTab();
        UpdateHiddenDiffHunkVisibility(value);
        OnPropertyChanged(nameof(SideProviderStatusNotice));
        InvalidatePullRequestNumberLookup();
        if (!value) RetireFileTreeDirectoryLoads();
        ++_fileTreeRevealViewEpoch;
        RefreshInspectorExternalTextWatch();
        RefreshInspectorDocxWatch();
        RefreshObservedInspectorSource();
        if (!value)
        {
            _keyboardPullRequestListOwner = null;
            RetireReopeningPullRequest();
            SetRecordedReview(null);
            CancelSourceLineReview();
            ClearSourceRangeReview();
        }
        RefreshWorkspaceTextCreationScope();
        if (!value)
        {
            ResetGitLabPanel();
            InvalidateOpenPullRequestLocalBranch();
        }
        else OnPropertyChanged(nameof(ShowsOpenPullRequestLocalBranch));
        if (IsPullRequestTab && !IsStaticPreview)
        {
            // Tab changes precede opening the pane. Start one PR read only
            // once the view can issue a current ownership receipt.
            if (value) RefreshLiveInspector();
            else
            {
                ++_workspaceRequest;
                QueueDetailsLinkedPullRequestRefresh();
            }
            return;
        }
        if (!IsDiffTab || IsStaticPreview) return;
        if (value)
            RefreshLiveInspector();
        else
        {
            ++_workspaceRequest; // Any already-in-flight result can no longer publish.
            QueueDetailsLinkedPullRequestRefresh();
            StopStructuredDiff();
            IsDiffLoading = false;
        }
    }

    partial void OnActiveRightPanelTabChanged(string value)
    {
        ResetPrSeenHead();
        RefreshPrActivityCommentGroup();
        if (value != "Linked") CancelLocalIssueThreadPicker();
        RefreshInspectorSqliteScope();
        RefreshInspectorArchiveRasterScope();
        RefreshInspectorSvgScope();
        RefreshInspectorHtmlScope();
        RefreshInspectorWorkbookScope();
        RefreshInspectorEpubScope();
        ObserveRetainedInspectorSplit();
        if (value != "Files") ClearClosedOwnedFileTab();
        OnPropertyChanged(nameof(SideProviderStatusNotice));
        InvalidatePullRequestNumberLookup();
        if (value != "Files") RetireFileTreeDirectoryLoads();
        ++_fileTreeRevealViewEpoch;
        RefreshInspectorExternalTextWatch();
        RefreshInspectorDocxWatch();
        RefreshObservedInspectorSource();
        if (value != "PR")
        {
            _keyboardPullRequestListOwner = null;
            RetireReopeningPullRequest();
        }
        else SetClosedPullRequestView(null); // Manual open retires the one-shot receipt.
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
        var pr = CaptureClosedPullRequestView(tab);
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
        else if (pr is not null)
            SetClosedPullRequestView(pr);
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

    private InlineFileReference? _previewInspectorFile;
    private (string? Project, string? Context, long Visit, string Checkout)? _openFileScope;
    private (string? Project, string? Context, long Visit, string Checkout) CaptureOpenFileScope() =>
        (CurrentProject?.Id, ComposerContextId, ComposerDraftVisit, InspectorWorkingDirectory);

    public ObservableCollection<InspectorOpenFileTab> InspectorOpenFileTabs { get; } = [];

    private sealed record ClosedOwnedFileTab(InlineFileReference File, ProjectOption Project,
        (string? Project, string? Context, long Visit, string Checkout) Scope, long Epoch, int Request);
    private ClosedOwnedFileTab? _closedOwnedFileTab;

    public bool CanReopenClosedOwnedFileTab => _closedOwnedFileTab is { } closed && OwnsClosedOwnedFileTab(closed);

    private bool OwnsClosedOwnedFileTab(ClosedOwnedFileTab closed, int? reopening = null) =>
        ReferenceEquals(_closedOwnedFileTab, closed) && ReferenceEquals(CurrentProject, closed.Project) &&
        ActiveThread is not null && closed.Scope == CaptureOpenFileScope() && closed.Epoch == _fileTreeRevealViewEpoch &&
        (reopening ?? closed.Request) == _inspectorOpenFileRequest && !IsStaticPreview && !IsImportedPreview &&
        !IsOrchestrationClosing && !_hostLifetime.IsCancellationRequested &&
        IsRightPanelOpen && IsFilesTab && IsFileTreeVisible && !IsInspectorTextEditing &&
        ActiveInspectorFile is null && OpenFiles.Count == 0;

    private void ClearClosedOwnedFileTab()
    {
        if (_closedOwnedFileTab is null) return;
        _closedOwnedFileTab = null;
        OnPropertyChanged(nameof(CanReopenClosedOwnedFileTab));
    }

    [RelayCommand]
    private async Task ReopenClosedOwnedFileTabAsync()
    {
        if (_closedOwnedFileTab is not { } closed || !OwnsClosedOwnedFileTab(closed)) return;
        var root = closed.Scope.Checkout;
        var roots = InspectorLocalPreviewRoots(root);
        if (roots.Length == 0 || WorkspaceFilePreviewRoute.Resolve(closed.File.FullPath, root, roots) is not
            { Kind: WorkspaceFilePreviewKind.File, Path: { } full } ||
            !string.Equals(full, closed.File.FullPath, StringComparison.Ordinal))
        {
            ClearClosedOwnedFileTab();
            return;
        }

        try
        {
            using var read = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
            read.CancelAfter(TimeSpan.FromSeconds(2));
            var identity = await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(full, root, roots, read.Token);
            if (!OwnsClosedOwnedFileTab(closed)) return;
            if (identity is null || read.IsCancellationRequested)
            {
                ClearClosedOwnedFileTab();
                return;
            }

            // The normal open route increments its generation before
            // confirming the owner a second time.
            var nextRequest = unchecked(closed.Request + 1);
            await OpenFileInRightPanelCoreAsync(closed.File,
                () => OwnsClosedOwnedFileTab(closed) || OwnsClosedOwnedFileTab(closed, nextRequest),
                requireFile: true);
            if (ReferenceEquals(_closedOwnedFileTab, closed)) ClearClosedOwnedFileTab();
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_closedOwnedFileTab, closed)) ClearClosedOwnedFileTab();
        }
    }

    private void SynchronizeInspectorFileTabs()
    {
        var currentFiles = new HashSet<InlineFileReference>(OpenFiles, ReferenceEqualityComparer.Instance);
        for (var i = InspectorOpenFileTabs.Count - 1; i >= 0; i--)
            if (!currentFiles.Contains(InspectorOpenFileTabs[i].File)) InspectorOpenFileTabs.RemoveAt(i);
        for (var i = 0; i < OpenFiles.Count; i++)
        {
            var file = OpenFiles[i];
            if (i >= InspectorOpenFileTabs.Count || !ReferenceEquals(InspectorOpenFileTabs[i].File, file))
                InspectorOpenFileTabs.Insert(i, new(file));
            var tab = InspectorOpenFileTabs[i];
            tab.IsSelected = ReferenceEquals(ActiveInspectorFile, file);
            tab.IsPreview = ReferenceEquals(_previewInspectorFile, file);
        }
    }

    private void ResetStaleInspectorFileTabs()
    {
        if (_closedOwnedFileTab is { } closed && (closed.Scope != CaptureOpenFileScope() ||
            !ReferenceEquals(closed.Project, CurrentProject))) ClearClosedOwnedFileTab();
        if (_openFileScope is not { } scope || scope == CaptureOpenFileScope()) return;
        var retireViewer = ActiveInspectorFile is { } active && IndexOfOwnedFileTab(active) >= 0;
        _openFileScope = null;
        _previewInspectorFile = null;
        OpenFiles.Clear();
        SynchronizeInspectorFileTabs();
        if (!retireViewer) return;
        ActiveInspectorFile = null; // The editor's existing change hook retains the old scoped draft.
        IsViewingInspectorFile = false;
    }

    private int IndexOfOwnedFileTab(InlineFileReference file)
    {
        for (var index = 0; index < OpenFiles.Count; index++)
            if (ReferenceEquals(OpenFiles[index], file)) return index;
        return -1;
    }

    private bool OwnsInspectorFileTabs() => IsRightPanelOpen && IsFilesTab && IsFileViewerVisible &&
        !IsOrchestrationClosing && !_hostLifetime.IsCancellationRequested && _openFileScope == CaptureOpenFileScope();

    internal bool CanKeepInspectorFileTab(InlineFileReference file) =>
        OwnsInspectorFileTabs() && ReferenceEquals(_previewInspectorFile, file) && IndexOfOwnedFileTab(file) >= 0;

    internal void KeepInspectorFileTab(InlineFileReference file)
    {
        ResetStaleInspectorFileTabs();
        if (!CanKeepInspectorFileTab(file)) return;
        _previewInspectorFile = null;
        SynchronizeInspectorFileTabs();
    }

    internal Task SelectInspectorFileTabAsync(InlineFileReference file)
    {
        ResetStaleInspectorFileTabs();
        var epoch = _fileTreeRevealViewEpoch;
        var project = CurrentProject;
        bool OwnsTab() => epoch == _fileTreeRevealViewEpoch && ReferenceEquals(project, CurrentProject) &&
            OwnsInspectorFileTabs() && IndexOfOwnedFileTab(file) >= 0;
        if (!OwnsTab() || ReferenceEquals(ActiveInspectorFile, file)) return Task.CompletedTask;
        return OpenFileInRightPanelCoreAsync(file, OwnsTab, reselectTab: true);
    }

    internal Task PreviewInspectorTreeFileAsync(FileTreeNode node)
    {
        ResetStaleInspectorFileTabs();
        var scope = CaptureOpenFileScope();
        var epoch = _fileTreeRevealViewEpoch;
        var project = CurrentProject;
        bool OwnsNode() => IsRightPanelOpen && IsFilesTab && !IsViewingInspectorFile &&
            !IsOrchestrationClosing && !_hostLifetime.IsCancellationRequested && scope == CaptureOpenFileScope() &&
            epoch == _fileTreeRevealViewEpoch && ReferenceEquals(project, CurrentProject) &&
            !node.IsDirectory && VisibleFileTreeNodes.Any(row => ReferenceEquals(row, node));
        if (!OwnsNode()) return Task.CompletedTask;
        return OpenFileInRightPanelCoreAsync(CreateFileReference(node.FullPath), OwnsNode, asPreview: true);
    }

    [RelayCommand]
    private async Task CloseFileAsync(InlineFileReference file)
    {
        ResetStaleInspectorFileTabs();
        if (!OwnsInspectorFileTabs() || IndexOfOwnedFileTab(file) < 0) return;
        var request = ++_inspectorOpenFileRequest;
        var editKey = CaptureInspectorEditKey();
        var epoch = _fileTreeRevealViewEpoch;
        var project = CurrentProject;
        if (!await FlushInspectorTextBeforeCloseAsync(file) || request != _inspectorOpenFileRequest ||
            epoch != _fileTreeRevealViewEpoch || !ReferenceEquals(project, CurrentProject) ||
            editKey != CaptureInspectorEditKey() || !OwnsInspectorFileTabs()) return;
        var index = IndexOfOwnedFileTab(file);
        if (index < 0) return;
        if (ReferenceEquals(_previewInspectorFile, file)) _previewInspectorFile = null;
        OpenFiles.RemoveAt(index);
        if (ReferenceEquals(ActiveInspectorFile, file))
            ActiveInspectorFile = OpenFiles.Count == 0 ? null : OpenFiles[Math.Max(0, index - 1)];
        SynchronizeInspectorFileTabs();
        if (ActiveInspectorFile is null)
        {
            IsViewingInspectorFile = false;
            if (OpenFiles.Count == 0 && project is { IsRemote: false, IsArchived: false } &&
                ActiveThread is not null && !IsStaticPreview && !IsImportedPreview &&
                CaptureOpenFileScope() is { Context.Length: > 0, Checkout.Length: > 0 } scope)
            {
                _closedOwnedFileTab = new(file, project, scope, _fileTreeRevealViewEpoch, _inspectorOpenFileRequest);
                OnPropertyChanged(nameof(CanReopenClosedOwnedFileTab));
            }
        }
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
