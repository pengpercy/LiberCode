using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record ProjectSearchScope(WorkspaceTextCreationOwner Checkout, long Visit, long Surface);
    private sealed record StaleProjectSearchRetry(ProjectSearchScope Scope, string Query,
        bool MatchCase, bool WholeWord, bool Regex);
    // Passive presentation receipt only; it never admits a search or a file read.
    private sealed record ArchivedContentsDenial(WorkspaceTextCreationOwner Checkout, ThreadRecord Thread,
        ProjectOption Project, long Visit, long Surface, string Text);
    private ArchivedContentsDenial? _archivedContentsDenial;
    private bool _contentsDenialSupportObserved;
    private StaleProjectSearchRetry? _staleProjectSearchRetry;
    private ProjectSearchScope? _projectSearchScope;
    private CancellationTokenSource? _projectSearchWork;
    private readonly HashSet<ProjectContentMatch> _projectSearchTargets = new(ReferenceEqualityComparer.Instance);

    [ObservableProperty] private bool _isFileContentSearchMode;
    [ObservableProperty] private string _fileContentSearchQuery = "";
    [ObservableProperty] private bool _fileContentSearchMatchCase;
    [ObservableProperty] private bool _fileContentSearchWholeWord;
    [ObservableProperty] private bool _fileContentSearchUseRegex;
    [ObservableProperty] private string _fileContentSearchStatus = "";
    private sealed record ProjectContentPresentation(IReadOnlyList<ProjectContentMatch> Results,
        IReadOnlyDictionary<ProjectContentMatch, string> Headers, string Summary);

    private ProjectContentPresentation _projectContentPresentation = new([], new Dictionary<ProjectContentMatch, string>(), "");
    public IReadOnlyList<ProjectContentMatch> FileContentSearchResults => _projectContentPresentation.Results;
    public IReadOnlyDictionary<ProjectContentMatch, string> ProjectContentReturnedHeaders => _projectContentPresentation.Headers;

    public string FileContentSearchSummary => _projectContentPresentation.Summary;
    public bool HasFileContentSearchSummary => _projectContentPresentation.Summary.Length != 0;

    private void PublishProjectContentResults(IReadOnlyList<ProjectContentMatch> results, bool isIncomplete = false)
    {
        var groups = new Dictionary<string, (ProjectContentMatch First, int Count)>(StringComparer.Ordinal);
        foreach (var hit in results)
            groups[hit.RelativePath] = groups.TryGetValue(hit.RelativePath, out var previous)
                ? (previous.First, previous.Count + 1) : (hit, 1);
        var headers = new Dictionary<ProjectContentMatch, string>(groups.Count, ReferenceEqualityComparer.Instance);
        foreach (var (path, (first, count)) in groups)
            headers.Add(first, string.Format(UiText.T("{0} · 已返回 {1} 条结果"), path, count));

        // All presentation views belong to the same immutable published list.
        // If an old control sees the new index first, exact-reference lookup is empty.
        var formattedCount = results.Count.ToString(CultureInfo.CurrentCulture);
        var summary = results.Count == 0 ? "" : string.Format(UiText.T("结果：{0} 条 · 已显示文件：{1} 个"),
            isIncomplete ? formattedCount + "+" : formattedCount, groups.Count);
        _projectContentPresentation = new(results, headers, summary);
        OnPropertyChanged(nameof(ProjectContentReturnedHeaders));
        OnPropertyChanged(nameof(FileContentSearchResults));
        OnPropertyChanged(nameof(FileContentSearchSummary));
        OnPropertyChanged(nameof(HasFileContentSearchSummary));
    }

    public bool CanSearchProjectContent => CaptureProjectSearchScope() is not null;

    // This shortcut can only use the already committed ordinary local tree.
    // The returned guard captures that exact tree, scope and registered project.
    internal Func<bool>? CaptureProjectContentShortcutOwner()
    {
        if (!ProjectContentSearch.IsSupported || CaptureProjectSearchScope() is not { } scope ||
            _fileTreeReload is not { HasSnapshot: true } tree || CurrentProject is not { } project)
            return null;
        bool Owns() => !IsInspectorTextEditing && !IsWorkspaceTextCreationOpen && !IsFileTreeRefreshOverBudget &&
            ActiveThread is { ImportedConversation: null, LocalSideChatParentId: null } &&
            !tree.Sequence.IsPending && OwnsFileTreeReload(tree) && ReferenceEquals(CurrentProject, project) &&
            CaptureProjectSearchScope() == scope;
        return Owns() ? Owns : null;
    }

    public bool CanRetryStaleProjectContentSearch =>
        _staleProjectSearchRetry is { } retry && OwnsProjectSearchRetry(retry);

    private bool OwnsProjectSearchRetry(StaleProjectSearchRetry retry) =>
        _projectSearchWork is null && IsFileContentSearchMode && CaptureProjectSearchScope() == retry.Scope &&
        FileContentSearchQuery == retry.Query && FileContentSearchMatchCase == retry.MatchCase &&
        FileContentSearchWholeWord == retry.WholeWord && FileContentSearchUseRegex == retry.Regex;

    private void SetStaleProjectSearchRetry(StaleProjectSearchRetry? retry)
    {
        if (_staleProjectSearchRetry == retry) return;
        _staleProjectSearchRetry = retry;
        OnPropertyChanged(nameof(CanRetryStaleProjectContentSearch));
    }

    [RelayCommand]
    private void RetryStaleProjectContentSearch()
    {
        if (_staleProjectSearchRetry is not { } retry || !OwnsProjectSearchRetry(retry)) return;
        // Scheduling consumes the receipt and uses the original bounded authorized scan.
        // It never opens the stale hit or changes the query/options.
        ScheduleProjectContentSearch();
    }

    private ProjectSearchScope? CaptureProjectSearchScope() =>
        !_hostLifetime.IsCancellationRequested && CurrentWorkspaceTextCreationOwner() is { } checkout &&
        (ActiveThread is not { } thread ||
            !_archivedThreads.Contains(thread.ThreadId) && _delegations.FindByChild(thread.ThreadId) is null)
            ? new(checkout, ComposerDraftVisit, _fileTreeRevealViewEpoch) : null;

    private void RefreshProjectContentSearchScope()
    {
        if ((_projectSearchScope ?? _staleProjectSearchRetry?.Scope) is { } previous &&
            previous != CaptureProjectSearchScope())
        {
            ClearProjectContentSearch();
            FileContentSearchQuery = "";
        }
        OnPropertyChanged(nameof(CanSearchProjectContent));
        RefreshArchivedContentsDenial();
    }

    // Only an already archived, exact ordinary local conversation can own
    // this explanation. All other missing scopes keep their original behavior.
    private ArchivedContentsDenial? CaptureArchivedContentsDenial()
    {
        if (!IsFileContentSearchMode || !_contentsDenialSupportObserved || _hostLifetime.IsCancellationRequested ||
            IsViewingNativeAgent || IsScheduledWorker || IsOrchestrationClosing ||
            CurrentWorkspaceTextCreationOwner() is not { } checkout ||
            ActiveThread is not { LocalSideChatParentId: null, ImportedConversation: null, IsBorrowedWorktree: false,
                ForkedFrom: null, ImportedOmittedMessageCount: 0 } thread ||
            checkout.ThreadId != thread.ThreadId || checkout.ProjectId != thread.ProjectId ||
            !_archivedThreads.Contains(thread.ThreadId) ||
            _threadUiStates.GetValueOrDefault(thread.ThreadId) is not { IsArchived: true, WorktreePath: null } ||
            _delegations.FindByChild(thread.ThreadId) is not null ||
            Threads.Count(row => row.ThreadId == thread.ThreadId) != 1 || !Threads.Any(row => ReferenceEquals(row, thread)) ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project || project.Id != thread.ProjectId ||
            !ProjectWorkspace.PathComparer.Equals(project.Location, checkout.Root) ||
            Projects.Count(row => row.Id == project.Id) != 1 || !Projects.Any(row => ReferenceEquals(row, project)) ||
            CaptureProjectSearchScope() is not null || _projectSearchWork is not null || _projectSearchScope is not null ||
            _staleProjectSearchRetry is not null || _projectSearchTargets.Count != 0 || FileContentSearchResults.Count != 0 ||
            FileContentSearchSummary.Length != 0) return null;
        return new(checkout, thread, project, ComposerDraftVisit, _fileTreeRevealViewEpoch,
            UiText.T("此会话无法搜索工作区文件内容。"));
    }

    private static bool SameArchivedContentsDenial(ArchivedContentsDenial a, ArchivedContentsDenial b) =>
        a.Checkout == b.Checkout && ReferenceEquals(a.Thread, b.Thread) && ReferenceEquals(a.Project, b.Project) &&
        a.Visit == b.Visit && a.Surface == b.Surface && a.Text == b.Text;

    private void RefreshArchivedContentsDenial()
    {
        var previous = _archivedContentsDenial;
        var current = CaptureArchivedContentsDenial();
        if (current is not null && (FileContentSearchStatus.Length == 0 ||
            previous is not null && FileContentSearchStatus == previous.Text))
        {
            // Install the fresh exact owner before synchronous feedback observers.
            // Do not publish again or restore a retired receipt after the callback.
            _archivedContentsDenial = previous is not null && SameArchivedContentsDenial(previous, current) ? previous : current;
            if (FileContentSearchStatus != current.Text) FileContentSearchStatus = current.Text;
            return;
        }
        _archivedContentsDenial = null;
        if (previous is not null && FileContentSearchStatus == previous.Text) FileContentSearchStatus = "";
    }

    partial void OnIsFileContentSearchModeChanged(bool value)
    {
        // Contents mode hides the filename tree just like leaving Files.
        // A return to the same tree is not permission to resume old disclosures.
        if (value) RetireFileTreeDirectoryLoads(collapseRetiredDisclosures: true);
        ScheduleProjectContentSearch();
    }
    partial void OnFileContentSearchQueryChanged(string value) => ScheduleProjectContentSearch();
    partial void OnFileContentSearchMatchCaseChanged(bool value) => ScheduleProjectContentSearch();
    partial void OnFileContentSearchWholeWordChanged(bool value) => ScheduleProjectContentSearch();
    partial void OnFileContentSearchUseRegexChanged(bool value) => ScheduleProjectContentSearch();

    private void ClearProjectContentSearch()
    {
        var old = _projectSearchWork;
        _projectSearchWork = null;
        _projectSearchScope = null;
        old?.Cancel();
        SetStaleProjectSearchRetry(null);
        _projectSearchTargets.Clear();
        PublishProjectContentResults([]);
        // Only our own passive text is reconciled at the end of scheduling or
        // scope refresh. Clearing it here would introduce a new synchronous
        // feedback callback before the old scheduling decision. All unrelated
        // statuses retain the original clear behavior.
        if (_archivedContentsDenial is not { } prior || FileContentSearchStatus != prior.Text)
        {
            _archivedContentsDenial = null;
            FileContentSearchStatus = "";
        }
    }

    private void ScheduleProjectContentSearch()
    {
        ClearProjectContentSearch();
        // Reuse the existing mode support observation, never probe the helper
        // from the new passive owner/status refresh.
        _contentsDenialSupportObserved = IsFileContentSearchMode && ProjectContentSearch.IsSupported;
        if (IsFileContentSearchMode && !_contentsDenialSupportObserved)
        {
            _archivedContentsDenial = null;
            FileContentSearchStatus = UiText.T("此平台暂不支持项目内容搜索。");
            return;
        }
        if (!IsFileContentSearchMode || CaptureProjectSearchScope() is not { } scope ||
            string.IsNullOrWhiteSpace(FileContentSearchQuery) || FileContentSearchQuery.Any(char.IsControl) ||
            FileContentSearchQuery.Length > VisibleFileContents.MaximumWordLength)
        {
            RefreshArchivedContentsDenial();
            return;
        }
        // This is the existing explicit eligible search; its own searching
        // status replaces any retained passive text. No intermediate extra
        // denial-clear notification can admit a second scan.
        _archivedContentsDenial = null;
        _projectSearchScope = scope;
        _ = RunProjectContentSearchAsync(scope, FileContentSearchQuery, FileContentSearchMatchCase, FileContentSearchWholeWord, FileContentSearchUseRegex);
    }

    private bool OwnsProjectSearch(ProjectSearchScope scope, CancellationTokenSource work) =>
        ReferenceEquals(_projectSearchWork, work) && _projectSearchScope == scope &&
        IsFileContentSearchMode && CaptureProjectSearchScope() == scope;

    private async Task RunProjectContentSearchAsync(ProjectSearchScope scope, string query, bool matchCase, bool wholeWord, bool useRegex)
    {
        using var work = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _projectSearchWork = work;
        work.CancelAfter(TimeSpan.FromSeconds(5));
        FileContentSearchStatus = UiText.T("正在搜索项目文件…");
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), work.Token);
            var result = await Task.Run(() =>
                ProjectContentSearch.SearchAsync(scope.Checkout.Root, query, matchCase, wholeWord, work.Token, useRegex), work.Token);
            if (!OwnsProjectSearch(scope, work) || work.IsCancellationRequested) return;
            foreach (var hit in result.Matches) _projectSearchTargets.Add(hit);
            PublishProjectContentResults(result.Matches, result.IsIncomplete);
            if (!OwnsProjectSearch(scope, work) || work.IsCancellationRequested ||
                !ReferenceEquals(FileContentSearchResults, result.Matches)) return;
            var status = result.RootUnavailable ? UiText.T("无法读取当前项目文件") :
                result.IsIncomplete ? UiText.T("仅显示部分搜索结果") :
                result.Matches.Count == 0 ? UiText.T("没有匹配结果") : "";
            if (result.IgnoreRulesUnavailable)
            {
                var ignore = UiText.T("未能应用 Git 忽略规则。");
                status = status.Length == 0 ? ignore : status + " " + ignore;
            }
            if (result.RootIgnoreRulesUnavailable)
            {
                var ignore = UiText.T("无法完整应用 .ignore 规则，未应用这些规则。");
                status = status.Length == 0 ? ignore : status + " " + ignore;
            }
            var fallback = UiText.T("正则表达式无效，已按字面文本搜索。");
            FileContentSearchStatus = !result.IsLiteralFallback ? status :
                status.Length == 0 ? fallback : fallback + " " + status;
        }
        catch (RegexMatchTimeoutException)
        {
            if (OwnsProjectSearch(scope, work)) FileContentSearchStatus = UiText.T("正则表达式搜索超时。");
        }
        catch (NotSupportedException) when (useRegex)
        {
            if (OwnsProjectSearch(scope, work)) FileContentSearchStatus = UiText.T("不支持此正则表达式。");
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            if (OwnsProjectSearch(scope, work)) FileContentSearchStatus = UiText.T("查找超时");
        }
        catch (Exception)
        {
            // This is a fire-and-forget property callback. Observe failures without
            // retaining or reporting user-entered query or path data.
            if (OwnsProjectSearch(scope, work)) FileContentSearchStatus = UiText.T("查找失败");
        }
        finally { if (ReferenceEquals(_projectSearchWork, work)) _projectSearchWork = null; }
    }

    internal bool OwnsProjectContentKeyboardResult(IReadOnlyList<ProjectContentMatch> results, ProjectContentMatch hit) =>
        IsFileContentSearchMode && ReferenceEquals(results, FileContentSearchResults) && _projectSearchTargets.Contains(hit) &&
        _projectSearchScope is { } scope && scope == CaptureProjectSearchScope();

    [RelayCommand]
    private async Task OpenFileContentSearchResultAsync(ProjectContentMatch? hit)
    {
        if (hit is null || hit.LineNumber < 1 || hit.Ranges.Count == 0 || !_projectSearchTargets.Contains(hit) ||
            _projectSearchScope is not { } scope || scope != CaptureProjectSearchScope()) return;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        var old = _projectSearchWork;
        _projectSearchWork = work;
        old?.Cancel();
        work.CancelAfter(TimeSpan.FromSeconds(5));
        bool Current() => OwnsProjectSearch(scope, work) && !work.IsCancellationRequested && _projectSearchTargets.Contains(hit);
        try
        {
            // Never fall back to a pathname-based preview read when verification fails.
            var file = await Task.Run(() => ProjectContentSearch.OpenVerifiedPreviewAsync(
                scope.Checkout.Root, hit, work.Token), work.Token);
            if (!Current()) return;
            if (file is null)
            {
                var retry = new StaleProjectSearchRetry(scope, FileContentSearchQuery,
                    FileContentSearchMatchCase, FileContentSearchWholeWord, FileContentSearchUseRegex);
                ClearProjectContentSearch();
                if (!OwnsProjectSearchRetry(retry)) return;
                FileContentSearchStatus = UiText.T("文件已更改，请重新搜索。");
                if (OwnsProjectSearchRetry(retry)) SetStaleProjectSearchRetry(retry);
                return;
            }
            var preview = new ContentPreview(file.Text, FormatInspectorText(new(file.Text, false)), IsUtf8: false);
            // The list shows a bounded snippet, but navigation always uses
            // the verified full source and the original line's UTF-16 range.
            await OpenFileInRightPanelCoreAsync(new InlineFileReference(Path.GetFileName(file.FullPath),
                file.FullPath, hit.LineNumber.ToString(CultureInfo.InvariantCulture), "", "", hit.Ranges[0].Start + 1),
                Current, searchPreview: preview);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception)
        {
            if (Current()) FileContentSearchStatus = UiText.T("无法读取当前项目文件");
        }
        finally { if (ReferenceEquals(_projectSearchWork, work)) _projectSearchWork = null; }
    }
}
