using LiberCode.Core.Processes;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Git;
using LiberCode.Core.Integrations;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class DiffFileGroupViewModel : ObservableObject
{
    public string Status { get; }
    public string RelativePath { get; }
    public string ClipboardPath { get; }
    public int AddedLines { get; }
    public int RemovedLines { get; }
    public IReadOnlyList<DiffLine> Lines { get; }
    public ChangedFileKind ChangeKind { get; }
    internal string? PreviewPath { get; }
    internal string? BaselineObject { get; }
    internal string? CheckoutRoot { get; }
    internal string? FullVersionPath { get; }
    internal string? FullVersionPreviousPath { get; }
    public bool OffersFullVersions => FullVersionPath is not null && BaselineObject is not null && CheckoutRoot is not null &&
        !IsBinary && (Status is "A" or "D" || Status == "M" && (AddedLines > 0 || RemovedLines > 0) ||
            Status == "R" && CanVerifyFullVersionSource);
    public bool ShowsFullVersionsControl => OffersFullVersions && IsExpanded;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsFullVersions), nameof(OldFullVersionMissingNewline), nameof(NewFullVersionMissingNewline))]
    private GitDiffFileVersions? _fullVersions;
    public bool ShowsFullVersions => FullVersions is not null;
    public bool OldFullVersionMissingNewline => FullVersions?.OldContents is { Length: > 0 } old && !old.EndsWith('\n');
    public bool NewFullVersionMissingNewline => FullVersions?.NewContents is { Length: > 0 } current && !current.EndsWith('\n');
    [ObservableProperty] private bool _isReadingFullVersions;
    [ObservableProperty] private bool _isFullVersionSourceStale;
    internal GitFileDiffEntry ReviewEntry { get; }
    internal IReadOnlyList<GitFileDiffLine> ReviewSourceRows => ReviewEntry.Lines;
    internal bool CanVerifyFullVersionSource { get; }

    internal bool PathIsWorkingDirectoryRelative { get; }
    public bool OffersFilePreview => PreviewPath is not null;
    public bool IsBinary { get; }
    [ObservableProperty]
    private bool _isShown = true;

    public bool? IsNowExecutable { get; }
    public bool ShowsExecutableChange => IsExpanded && IsNowExecutable.HasValue;
    public string ExecutableChangeLabel => IsNowExecutable is true
        ? UiText.T("已添加可执行权限。") : UiText.T("已移除可执行权限。");
    public bool OffersUnstagedHunks => !IsBinary && Status == "M" &&
        (IsNowExecutable is null || AddedLines > 0 || RemovedLines > 0) &&
        (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());
    internal bool LineCountsUnavailable { get; }
    public string AddedLabel => LineCountsUnavailable ? "—" : $"+{DisplayAddedLines}";
    public string RemovedLabel => LineCountsUnavailable ? "" : $"-{DisplayRemovedLines}";
    public string StatusIconKey => Status switch
    {
        "A" => "PlusIcon",
        "D" => "CloseIcon",
        _ => "FileDiffIcon"
    };
    public IBrush StatusBrush => Status switch
    {
        "A" => SolidColorBrush.Parse("#16A34A"),
        "D" => SolidColorBrush.Parse("#DC2626"),
        _ => SolidColorBrush.Parse("#D97706")
    };

    public string? PreviousPath { get; }
    public string DisplayPath => PreviousPath is { Length: > 0 } source && source != RelativePath
        ? $"{source} → {RelativePath}" : RelativePath;

    public string DiffDisclosureLabel => string.Format(System.Globalization.CultureInfo.CurrentCulture,
        UiText.T(IsExpanded ? "收起 {0}" : "展开 {0}"), DisplayPath);
    public bool IsWaitingForDiffLines => IsExpanded && !IsBinary && Lines.Count == 0 &&
        (AddedLines > 0 || RemovedLines > 0);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiffDisclosureLabel), nameof(IsWaitingForDiffLines), nameof(ShowsExecutableChange), nameof(ShowsFullVersionsControl))]
    private bool _isExpanded;

    public DiffFileGroupViewModel(GitFileDiffEntry entry, bool expanded, string? previewPath = null, string? workspacePath = null,
        string? checkoutRoot = null, string? baselineObject = null, string? fullVersionPath = null,
        string? fullVersionPreviousPath = null, bool deferBodyPresentation = false)
    {
        _deferBodyPresentation = deferBodyPresentation;
        Status = entry.Status;
        IsBinary = entry.IsBinary;
        IsNowExecutable = entry.IsNowExecutable;
        RelativePath = entry.RelativePath;
        PreviousPath = entry.PreviousPath;
        ClipboardPath = workspacePath ?? RelativePath;
        PreviewPath = previewPath;
        CheckoutRoot = checkoutRoot;
        BaselineObject = baselineObject;
        FullVersionPath = fullVersionPath;
        FullVersionPreviousPath = fullVersionPreviousPath;
        PathIsWorkingDirectoryRelative = entry.PathIsWorkingDirectoryRelative;
        ChangeKind = ChangedFileClassifier.Classify(entry.RelativePath);
        AddedLines = entry.AddedLines;
        LineCountsUnavailable = entry.LineCountsUnavailable;
        RemovedLines = entry.RemovedLines;
        Lines = entry.Lines.Select(l => new DiffLine(l.LineNumber, l.Marker, l.Content)
            { MissingNewline = l.MissingNewline }).ToArray();
        ReviewEntry = entry;
        CanVerifyFullVersionSource = !entry.IsBinary &&
            (entry.Status == "M" && (entry.AddedLines > 0 || entry.RemovedLines > 0) ||
             entry.Status == "R" && FullVersionPreviousPath is not null &&
                !entry.OmitsDisplayedLines && !entry.LineCountsUnavailable) &&
            entry.Lines.Count(line => line.Marker == "+") == entry.AddedLines &&
            entry.Lines.Count(line => line.Marker == "-") == entry.RemovedLines;
        _isExpanded = expanded;
    }
}

internal enum PullRequestCheckDisplayState { Unknown, Passed, Running, Failed, Cancelled }

public sealed partial class PullRequestItemViewModel : ObservableObject
{
    private static readonly HttpClient AvatarHttp = CreateAvatarHttpClient();
    private static readonly ConcurrentDictionary<string, Bitmap> AvatarCache = new(StringComparer.OrdinalIgnoreCase);

    private static HttpClient CreateAvatarHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            UseProxy = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LiberCode/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("image/*");
        return client;
    }

    public PullRequestDetail Model { get; }
    public bool OffersDetailsChecksDraft { get; init; }
    internal InspectorReviewDraftSource? ReviewDraftSource { get; set; }
    internal PalettePullRequestObservation? PaletteObservation { get; set; }
    internal bool HasUnambiguousPrSeenHeadObservation { get; set; }
    internal PrActivityReviewScope? ActivityReviewScope { get; set; }
    internal string? ActivityTimelineSignature { get; }
    public bool OffersBodyReviewDraft => ReviewDraftSource is not null && Model.BodyReviewFindings is { Count: > 0 };
    internal bool IsLocallyLinked { get; set; }
    [ObservableProperty] private string _threadLinkAction = "";
    public int Number => Model.Number;
    public string NumberLabel => $"#{Model.Number}";
    public string Title => Model.Title;
    public string State => Model.State;
    public string Url => Model.Url;
    public string Repository => Model.Repository;
    public string RepoAndNumber => string.IsNullOrEmpty(Model.Repository) ? $"#{Model.Number}" : $"{Model.Repository} #{Model.Number}";
    public string HeadRefName => Model.HeadRefName;
    public string BaseRefName => Model.BaseRefName;
    public string BranchFlow => $"{Model.HeadRefName} → {Model.BaseRefName}";
    public string ReverseBranchFlow => $"{Model.BaseRefName} ← {Model.HeadRefName}";
    public string Author => string.IsNullOrEmpty(Model.Author) ? "GitHub" : Model.Author;
    public string AuthorInitial => Author.Length > 0 ? Author[..1].ToUpperInvariant() : "G";
    // The existing live observation must already bind the exact canonical
    // route. This is display/clipboard eligibility only; no new URL parser.
    public bool HasVerifiedPrCopyLink => ReviewDraftSource is { } source &&
        Model.IssueReferenceRepository is { } repository &&
        string.Equals(Url, source.Url, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Url, repository.AbsoluteUri + "pull/" +
            Number.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
    public string CheckoutCommand => $"gh pr checkout {Model.Number}";
    public string AdditionsLabel => $"+{Model.Additions:N0}";
    public string DeletionsLabel => $"-{Model.Deletions:N0}";
    public string ChangedFilesLabel => string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("{0} 个文件"), Model.ChangedFiles);
    public string Body => string.IsNullOrWhiteSpace(Model.Body) ? UiText.T("暂无描述。") : Model.Body;
    public bool IsMerged => string.Equals(Model.State, "MERGED", StringComparison.OrdinalIgnoreCase);
    public bool IsClosed => string.Equals(Model.State, "CLOSED", StringComparison.OrdinalIgnoreCase);
    // ObservedDraft is only supplied for an explicitly open live snapshot and
    // is not serialized to the offline list. Unknown is not a draft observation.
    public bool IsObservedDraft => string.Equals(Model.State, "OPEN", StringComparison.OrdinalIgnoreCase) &&
        Model.ObservedDraft is true;
    public string StateLabel => IsMerged ? UiText.T("已合并") : IsClosed ? UiText.T("已关闭") :
        IsObservedDraft ? UiText.T("草稿") : UiText.T("开启中");
    public IBrush StateForeground => IsMerged
        ? SolidColorBrush.Parse("#7C3AED")
        : IsClosed ? SolidColorBrush.Parse("#DC2626") : SolidColorBrush.Parse("#16A34A");
    public IBrush StateBackground => IsMerged
        ? SolidColorBrush.Parse("#187C3AED")
        : IsClosed ? SolidColorBrush.Parse("#18DC2626") : SolidColorBrush.Parse("#1816A34A");
    public string RelativeUpdatedLabel => FormatRelativeTime(Model.UpdatedAt);
    public string UpdatedPrefixLabel => string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("更新于 {0}"), RelativeUpdatedLabel);
    public IReadOnlyList<string> Reviewers => Model.Reviewers ?? [];
    public IReadOnlyList<string> Labels => Model.Labels ?? [];
    public IReadOnlyList<PullRequestCheckItem> Checks => Model.Checks ?? [];
    private IReadOnlyList<PullRequestCommentItem>? _revealedIssueComments;
    internal bool HasAdditionalRevealedIssueComments => _revealedIssueComments is not null;
    public IReadOnlyList<PullRequestCommentItem> Comments => _revealedIssueComments ?? Model.Comments ?? [];
    internal bool AttachIssueCommentForReveal(PullRequestCommentItem comment)
    {
        if (comment.IssueCommentUrl is null || Comments.Any(existing => existing.IssueCommentUrl == comment.IssueCommentUrl) ||
            (_revealedIssueComments?.Count ?? 0) - (Model.Comments?.Count ?? 0) >= 8) return false;
        _revealedIssueComments = [.. Comments, comment];
        OnPropertyChanged(nameof(Comments));
        OnPropertyChanged(nameof(HasComments));
        OnPropertyChanged(nameof(CommentsHeaderLabel));
        OnPropertyChanged(nameof(CommentsOldestFirst));
        OnPropertyChanged(nameof(CommentsNewestFirst));
        return true;
    }
    public IReadOnlyList<string> ReviewVerdictLabels
    {
        get
        {
            var beforeObservedCommit = PullRequestReviewDisplayEvidence.ApprovalsBeforeObservedCommit(Model);
            return (Model.ReviewVerdicts ?? []).Select(review =>
                $"{(review.Reviewer.Length == 0 ? UiText.T("已删除的审查者") : review.Reviewer)} · " +
                UiText.T(!review.Approved ? "要求修改" : beforeObservedCommit.Contains(review.Reviewer)
                    ? "已批准（早于已加载提交）" : "已批准")).ToArray();
        }
    }
    public bool HasReviewVerdicts => Model.ReviewVerdicts is { Count: > 0 };
    public string ReviewersSummary => Reviewers.Count == 0 ? UiText.T("无") : string.Join(", ", Reviewers);
    public string LabelsSummary => Labels.Count == 0 ? UiText.T("无") : string.Join(", ", Labels);
    public bool HasChecks => Checks.Count > 0;
    public bool HasComments => Comments.Count > 0;
    // These are display-only classifications of the already loaded rollup,
    // matching the native GitHub CheckRun/StatusContext evidence. They do
    // not change ranking, permissions, merge eligibility or action context.
    public bool HasFailingChecks => Checks.Any(IsFailedCheck);
    public string ChecksStatusIconKey => HasFailingChecks ? "CircleAlertIcon" : "ClockIcon";
    public string ChecksStatusSummary
    {
        get
        {
            if (Checks.Count == 0) return UiText.T("未报告任何检查");
            var failed = Checks.Count(IsFailedCheck);
            if (failed == 0)
                return string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("{0} 项检查"), Checks.Count);
            var passed = Checks.Count(IsPassedCheck);
            return failed == 1
                ? string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("1 项检查失败 · {0}/{1} 通过"), passed, Checks.Count)
                : string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("{0} 项检查失败 · {1}/{2} 通过"), failed, passed, Checks.Count);
        }
    }

    private static bool IsFailedCheck(PullRequestCheckItem check) =>
        check.Status.Equals("COMPLETED", StringComparison.OrdinalIgnoreCase)
            ? check.Conclusion.ToUpperInvariant() is "FAILURE" or "TIMED_OUT" or "STARTUP_FAILURE" or "CANCELLED" or "ERROR"
            : check.Conclusion.Length == 0 && check.Status.ToUpperInvariant() is "FAILURE" or "ERROR";

    private static bool IsPassedCheck(PullRequestCheckItem check) => check.Conclusion.Length == 0
        ? string.Equals(check.Status, "SUCCESS", StringComparison.OrdinalIgnoreCase)
        : string.Equals(check.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(check.Conclusion, "SUCCESS", StringComparison.OrdinalIgnoreCase);
    // Individual checks share the existing aggregate's exact native evidence
    // for success and failure. Cancellation remains failing in the aggregate
    // but has its own neutral label. Unrecognized or conflicting evidence is
    // never shown as passing, and no action/filter decision uses this display.
    internal static PullRequestCheckDisplayState DescribeCheckDisplay(PullRequestCheckItem check)
    {
        if (check.Status.Equals("COMPLETED", StringComparison.OrdinalIgnoreCase) &&
            check.Conclusion.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase))
            return PullRequestCheckDisplayState.Cancelled;
        if (IsFailedCheck(check)) return PullRequestCheckDisplayState.Failed;
        if (IsPassedCheck(check)) return PullRequestCheckDisplayState.Passed;
        if (check.Conclusion.Length == 0 && check.Status.ToUpperInvariant() is "IN_PROGRESS" or "PENDING")
            return PullRequestCheckDisplayState.Running;
        return PullRequestCheckDisplayState.Unknown;
    }

    public string CommentsHeaderLabel => string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("评论（{0}）"), Comments.Count);
    public IReadOnlyList<PullRequestCommentItem> CommentsNewestFirst =>
        Comments.OrderByDescending(c => c.CreatedAt ?? DateTimeOffset.MinValue).ToArray();
    public IReadOnlyList<PullRequestCommentItem> CommentsOldestFirst =>
        Comments.OrderBy(c => c.CreatedAt ?? DateTimeOffset.MinValue).ToArray();

    [ObservableProperty]
    private Bitmap? _authorAvatar;

    public PullRequestItemViewModel(PullRequestDetail model)
    {
        Model = model;
        if (model.ActivityTimeline is { Count: > 0 } events)
        {
            // Bounded, precomputed membership/order identity. No bodies or
            // author text retained in the session reading-position key.
            var signature = string.Join(";", events.Select(item =>
                FormattableString.Invariant($"{item.Kind}:{item.Id}:{item.At.UtcTicks}")));
            ActivityTimelineSignature = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(signature)));
        }
        if (!string.IsNullOrWhiteSpace(model.Author))
            _ = LoadAuthorAvatarAsync(model.Author);
    }

    private async Task LoadAuthorAvatarAsync(string login)
    {
        if (AvatarCache.TryGetValue(login, out var cached))
        {
            Dispatcher.UIThread.Post(() => AuthorAvatar = cached);
            return;
        }

        var bytes = await FetchAvatarBytesAsync(login).ConfigureAwait(false);
        if (bytes is not { Length: > 0 }) return;

        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (!AvatarCache.TryGetValue(login, out var bitmap))
                {
                    using var stream = new MemoryStream(bytes);
                    bitmap = new Bitmap(stream);
                    AvatarCache[login] = bitmap;
                }
                AuthorAvatar = bitmap;
            }
            catch { }
        });
    }

    private static async Task<byte[]?> FetchAvatarBytesAsync(string login)
    {
        var url = $"https://github.com/{Uri.EscapeDataString(login)}.png?size=48";
        try
        {
            using var response = await AvatarHttp.GetAsync(url).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var data = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if (data.Length > 0) return data;
            }
        }
        catch { }

        // Fallback via system curl (respects macOS/Linux Surge/Clash/system proxy settings cleanly).
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                var psi = new ProcessStartInfo("curl")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-fsSL");
                psi.ArgumentList.Add("--max-time");
                psi.ArgumentList.Add("10");
                psi.ArgumentList.Add(url);
                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    using var ms = new MemoryStream();
                    await proc.StandardOutput.BaseStream.CopyToAsync(ms).ConfigureAwait(false);
                    await proc.WaitForExitAsync().ConfigureAwait(false);
                    if (proc.ExitCode == 0 && ms.Length > 0)
                        return ms.ToArray();
                }
            }
            catch { }
        }
        return null;
    }

    private static string FormatRelativeTime(DateTimeOffset? timestamp)
    {
        if (timestamp is not { } ts) return "";
        var span = DateTimeOffset.UtcNow - ts.ToUniversalTime();
        if (span.TotalMinutes < 1) return UiText.T("刚刚");
        if (span.TotalHours < 1) return string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("{0} 分钟前"), Math.Max(1, (int)span.TotalMinutes));
        if (span.TotalDays < 1) return string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("{0} 小时前"), (int)span.TotalHours);
        return string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("{0} 天前"), (int)span.TotalDays);
    }
}

public sealed partial class MainWindowViewModel
{
    public ObservableCollection<DiffFileGroupViewModel> InspectorDiffFiles { get; } = [];
    public ObservableCollection<PullRequestItemViewModel> InspectorRecentPullRequests { get; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleInspectorPullRequests), nameof(NoMatchingPullRequests))]
    private bool _onlyPassingOrUnknownChecks;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleInspectorPullRequests), nameof(NoMatchingPullRequests))]
    private string _pullRequestQuery = "";

    partial void OnOnlyPassingOrUnknownChecksChanged(bool value)
    {
        RetireReopeningPullRequest();
        FindLoadedPrNumberCommand.NotifyCanExecuteChanged();
    }

    private bool HasPullRequestFilter => OnlyPassingOrUnknownChecks || !string.IsNullOrWhiteSpace(PullRequestQuery);

    public IReadOnlyList<PullRequestItemViewModel> VisibleInspectorPullRequests
    {
        get
        {
            if (!HasPullRequestFilter) return InspectorRecentPullRequests;
            var query = new PullRequestListQuery(PullRequestQuery);
            var visible = InspectorRecentPullRequests.Where(row =>
                (!OnlyPassingOrUnknownChecks || PullRequestListProjection.MatchesPassingOrUnknownChecks(row.Model)) &&
                query.Matches(row.Model));
            return query.RankMatches(visible, row => row.Model);
        }
    }

    public bool NoMatchingPullRequests => HasPullRequestFilter && InspectorRecentPullRequests.Count > 0 &&
        VisibleInspectorPullRequests.Count == 0;

    private sealed record KeyboardPullRequestListOwner(string? ProjectId, string Checkout, string? ThreadId, long Visit);
    private KeyboardPullRequestListOwner? _keyboardPullRequestListOwner;

    private bool KeyboardPullRequestListOwnsCurrentView => _keyboardPullRequestListOwner is { } owner &&
        IsRightPanelOpen && IsPullRequestTab && owner.ProjectId == CurrentProject?.Id &&
        owner.ThreadId == ActiveThread?.ThreadId && owner.Visit == ComposerDraftVisit &&
        ProjectWorkspace.PathComparer.Equals(owner.Checkout, InspectorWorkingDirectory);

    private bool _showingOfflinePullRequestList;
    private (string? Project, string Checkout, bool Remote, bool Archived)? _richPullRequestScope;

    private void RefreshRichPullRequestScope(string checkout)
    {
        var project = CurrentProject;
        var scope = (Project: project?.Id, Checkout: checkout, Remote: project?.IsRemote == true,
            Archived: project?.IsArchived == true);
        if (_richPullRequestScope is { } previous && previous.Project == scope.Project &&
            ProjectWorkspace.PathComparer.Equals(previous.Checkout, scope.Checkout) &&
            previous.Remote == scope.Remote && previous.Archived == scope.Archived)
            return;

        InvalidateOpenPullRequestLocalBranch();
        _richPullRequestScope = scope;
        ResetPrSeenHead();
        OnlyPassingOrUnknownChecks = false;
        PullRequestQuery = "";
        _showingOfflinePullRequestList = false;
        SelectedPullRequest = null;
        InspectorRecentPullRequests.Clear();
        InspectorGitHubStatus = "";
    }

    private const string HideDiffTestFilesPreference = "inspector.diff.hideTestFiles";
    private bool? _hideDiffTestFiles;

    public bool HideDiffTestFiles
    {
        get
        {
            if (_hideDiffTestFiles is { } cached) return cached;
            try { _hideDiffTestFiles = PersistentEngine?.ReadSetting(HideDiffTestFilesPreference) == "true"; }
            catch (System.Data.Common.DbException) { _hideDiffTestFiles = false; }
            return _hideDiffTestFiles.GetValueOrDefault();
        }
        set
        {
            if (HideDiffTestFiles == value) return;
            _hideDiffTestFiles = value;
            try { PersistentEngine?.WriteSetting(HideDiffTestFilesPreference, value ? "true" : "false"); }
            catch (System.Data.Common.DbException) { }
            OnPropertyChanged(nameof(HideDiffTestFiles));
            UpdateDiffTestFileVisibility();
        }
    }

    public bool HasDiffTestFiles => InspectorDiffFiles.Any(IsDiffTestFile);

    public string DiffTestFilesTooltip
    {
        get
        {
            if (!HideDiffTestFiles) return UiText.T("隐藏测试文件");
            var count = InspectorDiffFiles.Count(row => IsDiffTestFile(row) && !row.IsShown);
            var format = UiText.IsEnglish && count == 1 ? "Show {0} hidden test file" : UiText.T("显示 {0} 个已隐藏的测试文件");
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, format, count);
        }
    }

    private static bool IsDiffTestFile(DiffFileGroupViewModel row) => row.ChangeKind is ChangedFileKind.Tests or ChangedFileKind.Mocks;

    private void UpdateDiffTestFileVisibility()
    {
        var hide = HideDiffTestFiles;
        foreach (var row in InspectorDiffFiles)
            row.IsShown = !hide || !IsDiffTestFile(row) ||
                string.Equals(row.RelativePath, InspectorHunks?.Path, StringComparison.Ordinal);
        OnPropertyChanged(nameof(HasDiffTestFiles));
        OnPropertyChanged(nameof(DiffTestFilesTooltip));
        OnPropertyChanged(nameof(DiffJumpRows));
    }

    [ObservableProperty]
    private string _diffCompareRef = "HEAD";

    [ObservableProperty]
    private string _diffTotalAddedLabel = "+0";

    [ObservableProperty]
    private string _diffTotalRemovedLabel = "-0";

    [ObservableProperty]
    private bool _isDiffLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPullRequestDetailVisible), nameof(IsPullRequestListVisible))]
    private PullRequestItemViewModel? _selectedPullRequest;

    [ObservableProperty]
    private string _activePullRequestSubTab = "Summary";

    [ObservableProperty]
    private bool _isPrDescriptionExpanded = true;

    [ObservableProperty]
    private bool _isPrChecksExpanded;

    [ObservableProperty]
    private bool _isPrCommentsExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrCommentsSortLabel), nameof(VisiblePrComments))]
    private bool _isPrCommentsNewestFirst = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrActivitySortLabel), nameof(PrActivitySortAction), nameof(VisiblePrActivityComments), nameof(VisiblePrActivityTimeline))]
    private bool _isPrActivityNewestFirst = true;

    public bool IsPullRequestDetailVisible => SelectedPullRequest is not null;
    public bool IsPullRequestListVisible => SelectedPullRequest is null;
    public bool IsPrSummarySubTab => ActivePullRequestSubTab == "Summary";
    public bool IsPrActivitySubTab => ActivePullRequestSubTab == "Activity";
    public bool IsPrCodeSubTab => ActivePullRequestSubTab == "Code";
    public string PrCommentsSortLabel => IsPrCommentsNewestFirst ? UiText.T("最新在前") : UiText.T("最早在前");
    public IReadOnlyList<PullRequestCommentItem> VisiblePrComments => SelectedPullRequest is null
        ? []
        : IsPrCommentsNewestFirst ? SelectedPullRequest.CommentsNewestFirst : SelectedPullRequest.CommentsOldestFirst;

    public string PrActivitySortLabel => IsPrActivityNewestFirst ? UiText.T("最新在前") : UiText.T("最早在前");
    public string PrActivitySortAction => IsPrActivityNewestFirst
        ? UiText.T("先显示最早的动态") : UiText.T("先显示最新的动态");

    // Only the visible Activity owns these rows and its own display order.
    public IReadOnlyList<PullRequestCommentItem> VisiblePrActivityComments
    {
        get
        {
            if (!IsRightPanelOpen || !IsPullRequestTab || !IsPrActivitySubTab ||
                PrActivityCommentGroup is { IsExpanded: false } || SelectedPullRequest is not { } pr ||
                CurrentPrActivityTimeline(pr).Count > 0) return [];
            if (CurrentPrActivityReviews(pr) is not { Count: > 0 } reviews)
                return IsPrActivityNewestFirst ? pr.CommentsNewestFirst : pr.CommentsOldestFirst;
            var all = pr.Comments.Concat(reviews);
            return (IsPrActivityNewestFirst ? all.OrderByDescending(row => row.CreatedAt ?? DateTimeOffset.MinValue)
                : all.OrderBy(row => row.CreatedAt ?? DateTimeOffset.MinValue)).ToArray();
        }
    }

    public bool HasPrActivityEntries => SelectedPullRequest is { } row &&
        (row.HasComments || CurrentPrActivityReviews(row).Count > 0 || CurrentPrActivityTimeline(row).Count > 0);

    partial void OnActivePullRequestSubTabChanged(string value)
    {
        OnPropertyChanged(nameof(IsPrSummarySubTab));
        OnPropertyChanged(nameof(IsPrActivitySubTab));
        RefreshPrActivityCommentGroup();
        OnPropertyChanged(nameof(IsPrCodeSubTab));
    }

    partial void OnSelectedPullRequestChanged(PullRequestItemViewModel? value)
    {
        ObservePrSeenHead(value);
        ClearPullRequestNumberIntent();
        RefreshSelectedPullRequestLink(value);
        InvalidateOpenPullRequestLocalBranch();
        OnPropertyChanged(nameof(VisiblePrComments));
        RefreshPrActivityCommentGroup();
        RefreshInspectorTabs();
        // Linked can refresh the shared PR rows while the PR tab is closed.
        // Retire the exact one-shot receipt even if the visible tabs did not change.
        if (_closedPullRequestView is { } closed && !OwnsClosedPullRequest(closed))
            SetClosedPullRequestView(null);
    }

    [RelayCommand]
    private void TogglePrDescriptionExpanded() => IsPrDescriptionExpanded = !IsPrDescriptionExpanded;

    [RelayCommand]
    private void TogglePrChecksExpanded() => IsPrChecksExpanded = !IsPrChecksExpanded;

    [RelayCommand]
    private void TogglePrCommentsExpanded() => IsPrCommentsExpanded = !IsPrCommentsExpanded;

    [RelayCommand]
    private void TogglePrCommentsSort() => IsPrCommentsNewestFirst = !IsPrCommentsNewestFirst;

    [RelayCommand]
    private void TogglePrActivitySort()
    {
        if (IsPrActivitySubTab && SelectedPullRequest is not null)
            IsPrActivityNewestFirst = !IsPrActivityNewestFirst;
    }

    public string SideChatContextTitle => ActiveThread?.Title is { Length: > 0 } title ? title : UiText.T("当前会话");

    [RelayCommand]
    private void ToggleDiffFileExpanded(DiffFileGroupViewModel? group)
    {
        if (group is not null && InspectorDiffFiles.Contains(group))
            SetDiffFileExpanded(group, !group.IsExpanded);
    }

    [RelayCommand]
    private void CollapseAllDiffFiles()
    {
        var shown = InspectorDiffFiles.Where(file => file.IsShown).ToArray();
        var anyExpanded = shown.Any(file => file.IsExpanded);
        foreach (var file in shown)
            SetDiffFileExpanded(file, !anyExpanded);
    }

    [RelayCommand]
    private void RefreshDiffFiles()
    {
        if (!IsRightPanelOpen || !IsDiffTab || IsStaticPreview || CurrentProject?.IsRemote == true) return;
        RetireHiddenDiffHunkReveal(discardNotes: true);
        ResetDiffHunkPanel();
        var request = ++_workspaceRequest;
        RetireCapturedPatchCounts();
        if (request != _workspaceRequest) return;
        QueueDetailsLinkedPullRequestRefresh();
        var root = InspectorWorkingDirectory;
        QueueStructuredDiff(root, request);
    }

    [RelayCommand]
    private void SelectPullRequest(PullRequestItemViewModel? pr)
    {
        if (pr is null || _showingOfflinePullRequestList || !InspectorRecentPullRequests.Contains(pr)) return;
        RetireReopeningPullRequest();
        RetirePrSeenHeadForExplicitSelection(pr);
        SelectedPullRequest = pr;
        ActivePullRequestSubTab = "Summary";
        if (ActiveRightPanelTab != "PR")
            SelectInspectorTab("PR");
    }

    [RelayCommand]
    private void BackToPullRequestList()
    {
        ResetPrSeenHead();
        RetireReopeningPullRequest();
        SelectedPullRequest = null;
    }

    [RelayCommand]
    private void SelectPullRequestSubTab(string tab)
    {
        if (!string.IsNullOrWhiteSpace(tab))
            ActivePullRequestSubTab = tab;
    }

    [RelayCommand]
    private void OpenPullRequestExternal(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out _)) return;
        try
        {
            if (OperatingSystem.IsLinux()) OpenLinuxDesktopResource(url);
            else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    [RelayCommand]
    private void ClearSideChat()
    {
        SideReply = "";
        SideMessageFeedback = "";
    }

    [RelayCommand]
    private void AddSideChatToConversation()
    {
        if (CanOpenPreviewSideThread)
        {
            OpenPreviewSideThreadInMainCommand.Execute(null);
            return;
        }

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(SideThreadPreview))
            parts.Add(SideThreadPreview.Trim());
        if (!string.IsNullOrWhiteSpace(SideReply))
            parts.Add(SideReply.Trim());

        if (parts.Count == 0)
        {
            SideMessageFeedback = UiText.T("侧聊暂无可添加到主对话的内容。");
            return;
        }

        var addition = string.Join("\n\n", parts);
        ComposerText = string.IsNullOrWhiteSpace(ComposerText)
            ? addition
            : ComposerText.TrimEnd() + "\n\n" + addition;
        SideReply = "";
        SideMessageFeedback = UiText.T("已添加到主对话输入框。");
    }

    [RelayCommand]
    private void CloseSideChatTab()
    {
        if (InspectorTabs.FirstOrDefault(t => t.Id == "Side Thread") is { } tab)
            CloseInspectorTabCommand.Execute(tab);
    }

    private async Task LoadStructuredDiffAsync(string root, int request,
        Func<CancellationToken, Task<GitDiffBaseReference?>> readBasis, CancellationToken cancelled)
    {
        GitDiffBaseReference? basis = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (!cancelled.IsCancellationRequested && request == _workspaceRequest) IsDiffLoading = true;
        });

        try
        {
            if (!Directory.Exists(root))
            {
                Dispatcher.UIThread.Post(PublishUnavailable);
                return;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancelled);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            // Resolving a configured base is part of the request. A vanished
            // checkout must reach the same unavailable projection even when
            // it is lost before that configuration probe can start Git.
            basis = await readBasis(timeout.Token);
            var branch = await _gitWorkspace.GetCurrentBranchAsync(root, timeout.Token);
            var checkoutRoot = await _gitWorkspace.GetRepositoryRootAsync(root, timeout.Token);
            Dispatcher.UIThread.Post(() =>
            {
                if (!cancelled.IsCancellationRequested)
                    SetCommittedBranchChangesScope(root, checkoutRoot, request, basis?.FullName);
            });
            GitWorkspaceFileDiffSnapshot? trackedFrame = null;
            try
            {
                var scan = await _gitWorkspace.BeginWorkspaceFileDiffAsync(root, basis?.FullName, metadataOnly: false, timeout.Token);
                if (scan.CompletionToken is not { } completion)
                {
                    Dispatcher.UIThread.Post(PublishUnavailable);
                    return;
                }
                var tracked = scan.Tracked;
                trackedFrame = tracked;
                Dispatcher.UIThread.Post(() => Publish(tracked, scanPending: true));
                var final = await completion.CompleteAsync(completionDelta: true, timeout.Token);
                var snapshot = final.CompletionMode switch
                {
                    GitWorkspaceDiffCompletionMode.Unchanged => final with { Entries = tracked.Entries },
                    GitWorkspaceDiffCompletionMode.AppendFiles => final with { Entries = [.. tracked.Entries, .. final.Entries] },
                    _ => final
                };
                Dispatcher.UIThread.Post(() => Publish(snapshot, scanPending: false));
            }
            catch (OperationCanceledException) when (!cancelled.IsCancellationRequested &&
                timeout.IsCancellationRequested && trackedFrame is { } partial && Directory.Exists(root))
            {
                Dispatcher.UIThread.Post(() => Publish(partial, scanPending: false));
            }

            void Publish(GitWorkspaceFileDiffSnapshot frame, bool scanPending)
            {
                if (cancelled.IsCancellationRequested || request != _workspaceRequest) return;
                if (!frame.IsAvailable)
                {
                    PublishUnavailable();
                    return;
                }
                RetireCapturedPatchCounts();
                if (cancelled.IsCancellationRequested || request != _workspaceRequest) return;
                IsDiffLoading = scanPending;
                DiffCompareRef = frame.UsesEmptyTree ? UiText.T("空树") : basis?.Label ?? "HEAD";
                // Non-empty totals are projected from the reconciled rows, including
                // their known/unknown state and the current whitespace setting.
                if (!frame.IsIncomplete && frame.Entries.Count == 0)
                {
                    DiffTotalAddedLabel = "+0";
                    DiffTotalRemovedLabel = "-0";
                }
                // Tracked rows are readable, but only a completed scan releases
                // file operations tied to the current full review snapshot.
                if (!frame.IsIncomplete)
                {
                    _diffRowsRequest = request;
                    SetBranchHistoryScope(root, request, branch, basis?.FullName, frame.BaselineObject);
                }
                var rowIdentity = frame.UsesEmptyTree ? "empty-tree" : $"{basis?.FullName ?? "HEAD"}:{branch}";
                // Tracked-only frames can already display patch bodies, without
                // enabling actions that require the final workspace snapshot.
                _diffBodyFrameRequest = request;
                ReconcileInspectorDiffRows(root, rowIdentity, frame.Entries, checkoutRoot, frame.BaselineObject, frame.IsIncomplete);
                // Reading memory describes the attached complete rows, not the provisional
                // tracked frame or the new request while its rows are being reconciled.
                if (!frame.IsIncomplete && request == _workspaceRequest && !cancelled.IsCancellationRequested)
                    _diffReadingPublishedRequest = request;
                var status = new List<string>(4);
                if (frame.IsIncomplete)
                    status.Add(UiText.T(scanPending ? "未跟踪文件仍在扫描。" : "未能完成未跟踪文件扫描。"));
                if (frame.OmitsUntrackedFilesAtLimit)
                    status.Add(UiText.T("已达到未跟踪文件的显示上限，部分文件未显示。"));
                if (frame.OmitsOversizedUntracked)
                    status.Add(UiText.T("Diff 未显示超过 256 MiB 的未跟踪文件。"));
                if (frame.Entries.Any(entry => entry.LineCountsUnavailable))
                    status.Add(UiText.T("部分未跟踪文件未读取，无法统计全部改动行数。"));
                if (frame.OmitsDisplayedLines)
                    status.Add(UiText.T("差异预览已达到行数上限，显示的改动不完整。"));
                if (status.Count == 0 && frame.Entries.Count == 0)
                    status.Add(UiText.T("工作区暂无改动。"));
                InspectorWorkspaceStatus = string.Join(" ", status);
                if (cancelled.IsCancellationRequested || request != _workspaceRequest) return;
                if (!scanPending && !frame.IsIncomplete && frame.CapturedPatchCountsCoverPreview &&
                    frame.OmitsDisplayedLines && !frame.OmitsOversizedUntracked && !frame.OmitsUntrackedFilesAtLimit &&
                    !frame.PatchesDeferred && frame.Entries.All(entry => !entry.LineCountsUnavailable))
                {
                    _capturedPatchCountsRequest = request;
                    RefreshCapturedPatchCountsNotice();
                }
                if (cancelled.IsCancellationRequested || request != _workspaceRequest) return;
                // Partial frames share the request but cannot authorize a reopened note.
                if (!scanPending && !frame.IsIncomplete) RestoreNotesFromCompletedDiffFrame(request);
            }
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
        catch (Exception)
        {
            Dispatcher.UIThread.Post(PublishUnavailable);
        }

        void PublishUnavailable()
        {
            if (cancelled.IsCancellationRequested || request != _workspaceRequest) return;
            RetireCapturedPatchCounts();
            if (cancelled.IsCancellationRequested || request != _workspaceRequest) return;
            IsDiffLoading = false;
            DiffCompareRef = basis?.Label ?? "";
            DiffTotalAddedLabel = "";
            DiffTotalRemovedLabel = "";
            _diffRowsRequest = request;
            ApplyInspectorDiffRows(root, "unavailable", [], null);
            InspectorWorkspaceStatus = UiText.T("无法读取此目录的 Git 差异。");
        }
    }

    private static string FormatDiffCount(string prefix, int count) =>
        count >= 1000 ? $"{prefix}{count / 1000.0:0.#}k" : $"{prefix}{count}";

    private Task LoadRichGitHubInspectorAsync(string root, string surface, int request) =>
        LoadRichGitHubInspectorForOwnerAsync(root, surface, request, null);

    private async Task LoadRichGitHubInspectorForOwnerAsync(string root, string surface, int request,
        PullRequestNumberLookupOwner? numberOwner, ReopeningPullRequest? reopening = null,
        PrSeenHeadReload? seenHeadReload = null)
    {
        // Only the optional one-shot acknowledgement needs these extra
        // publication barriers. List/status/property notifications can run
        // user navigation or request a newer read synchronously on this thread.
        bool ContinueSeenHeadReload(bool beforeSelection = true, PullRequestItemViewModel? installed = null)
        {
            if (seenHeadReload is null || (beforeSelection
                ? OwnsPrSeenHeadReloadSource(seenHeadReload, request)
                : OwnsPrSeenHeadReload(seenHeadReload, request) && ReferenceEquals(SelectedPullRequest, installed)))
                return true;
            CompletePrSeenHeadReload(seenHeadReload, request, successful: false);
            return false;
        }

        try
        {
            var (prs, error, verifiedRepository) = await _inspectorGitHub.GetRecentPullRequestSnapshotAsync(root, includeLocalCheckoutEvidence: true, includeReviewVerdicts: true, includeActivityTimeline: surface == "PR");
            Dispatcher.UIThread.Post(() =>
            {
                if (request != _workspaceRequest || reopening is not null &&
                    (!OwnsReopeningPullRequestScope(reopening) || !IsRightPanelOpen || !IsPullRequestTab) ||
                    seenHeadReload is not null && !OwnsPrSeenHeadReloadSource(seenHeadReload, request))
                {
                    CompletePrSeenHeadReload(seenHeadReload, request, successful: false);
                    return;
                }
                // Capture the original accepted request's display owner before
                // list/selection notifications can synchronously enter another visit.
                var activityProject = CurrentProject?.Id;
                var activityThread = ActiveThread?.ThreadId;
                var activityVisit = ComposerDraftVisit;
                var restoreExact = reopening is not null && ReferenceEquals(reopening, _reopeningPullRequest) &&
                    reopening.Request == request;
                if (restoreExact) RetireReopeningPullRequest();
                RememberComposerPullRequests(root, verifiedRepository, error is null ? prs : []);
                if (!ContinueSeenHeadReload()) return;
                var offline = false;
                if (PersistentEngine is { } sqlite && CurrentProject is { IsRemote: false, IsArchived: false } project &&
                    ProjectWorkspace.PathComparer.Equals(root, InspectorWorkingDirectory) && verifiedRepository is { } route)
                {
                    try
                    {
                        if (error is null) sqlite.SaveOfflinePullRequestList(project.Id, root, route, prs);
                        else if (sqlite.ReadOfflinePullRequestList(project.Id, root, route) is { } cached)
                        {
                            prs = cached;
                            offline = true;
                        }
                    }
                    catch (System.Data.Common.DbException)
                    {
                        // Offline cache availability does not change the live result.
                    }
                }
                if (!ContinueSeenHeadReload()) return;
                _showingOfflinePullRequestList = offline;
                var previousSelection = SelectedPullRequest;
                InspectorRecentPullRequests.Clear();
                if (!ContinueSeenHeadReload()) return;
                foreach (var pr in PullRequestListProjection.Rank(prs))
                {
                    if (!ContinueSeenHeadReload()) return;
                    var row = new PullRequestItemViewModel(pr);
                    if (error is null && !offline && verifiedRepository is { } reviewRepository)
                    {
                        BindPalettePullRequestSnapshot(row, reviewRepository, root);
                        if (request == _workspaceRequest && activityVisit == ComposerDraftVisit &&
                            activityThread == ActiveThread?.ThreadId && activityProject == CurrentProject?.Id)
                            BindPrSeenHeadObservation(row, prs);
                        if (surface == "PR")
                        {
                            BindInspectorReviewDraftSource(row, reviewRepository, root);
                            BindPrActivityReviewScope(row, prs, reviewRepository, root,
                                request, activityProject, activityThread, activityVisit);
                        }
                    }
                    if (!ContinueSeenHeadReload()) return;
                    InspectorRecentPullRequests.Add(row);
                    if (!ContinueSeenHeadReload()) return;
                }
                InspectorGitHubStatus = offline
                    ? UiText.T("离线显示上次保存的拉取请求列表。")
                    : error is not null ? UiText.T(error)
                    : prs.Count == 0 ? UiText.T("此仓库暂无拉取请求。") : "";
                if (!ContinueSeenHeadReload()) return;
                // Keep a detail only when the latest successful list contains
                // its exact repository/URL. An error or changed route must
                // not retain the old project's live details.
                var selected = error is null && previousSelection is { } previous
                    ? InspectorRecentPullRequests.FirstOrDefault(item => item.Number == previous.Number &&
                        item.Repository == previous.Repository && item.Url == previous.Url)
                    : null;
                if (!ContinueSeenHeadReload()) return;
                SelectedPullRequest = selected;
                if (!ContinueSeenHeadReload(beforeSelection: false, installed: selected)) return;
                if (restoreExact && reopening is { } exact)
                    SelectedPullRequest = error is null && !offline && verifiedRepository == exact.Repository
                        ? UniqueReopenedPullRequest(exact, request)
                        : null;
                // Sorting the list is only presentation; preserve the existing
                // initial-detail target from the source snapshot when present.
                // An explicit acknowledgement cannot silently visit another
                // PR when its own target disappears from the returned list.
                if (seenHeadReload is null && reopening is null && error is null && surface == "PR" && !HasPullRequestFilter && !KeyboardPullRequestListOwnsCurrentView &&
                    SelectedPullRequest is null && prs.Count > 0)
                    SelectedPullRequest = InspectorRecentPullRequests.FirstOrDefault(item =>
                        ReferenceEquals(item.Model, prs[0]) || prs[0].Url.Length > 0 &&
                        item.Number == prs[0].Number && item.Repository == prs[0].Repository && item.Url == prs[0].Url) ??
                        InspectorRecentPullRequests.FirstOrDefault();
                if (surface == "PR")
                    BindPullRequestNumberRepository(numberOwner, error is null && !offline ? verifiedRepository : null);
                CompletePrSeenHeadReload(seenHeadReload, request, successful: error is null && !offline);
            });
        }
        catch (Exception error)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (request != _workspaceRequest || reopening is not null &&
                    (!OwnsReopeningPullRequestScope(reopening) || !IsRightPanelOpen || !IsPullRequestTab) ||
                    seenHeadReload is not null && !OwnsPrSeenHeadReloadSource(seenHeadReload, request))
                {
                    CompletePrSeenHeadReload(seenHeadReload, request, successful: false);
                    return;
                }
                if (ReferenceEquals(reopening, _reopeningPullRequest)) RetireReopeningPullRequest();
                _showingOfflinePullRequestList = false;
                SelectedPullRequest = null;
                if (!ContinueSeenHeadReload(beforeSelection: false)) return;
                InspectorRecentPullRequests.Clear();
                if (!ContinueSeenHeadReload(beforeSelection: false)) return;
                InspectorGitHubStatus = error.Message;
                if (!ContinueSeenHeadReload(beforeSelection: false)) return;
                if (surface == "PR") InvalidatePullRequestNumberLookup();
                CompletePrSeenHeadReload(seenHeadReload, request, successful: false);
            });
        }
    }

    private PullRequestItemViewModel? UniqueReopenedPullRequest(ReopeningPullRequest target, int request)
    {
        var exact = InspectorRecentPullRequests.Where(item => item.Number == target.Number &&
            item.Url == target.Url &&
            item.ReviewDraftSource is { } source && source.Request == request &&
            source.Url == target.Url && source.Repository == target.Repository).Take(2).ToArray();
        return exact.Length == 1 ? exact[0] : null;
    }

    public void RevealPathInSystemFileManager(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return;
        try
        {
            if (OperatingSystem.IsMacOS())
                Process.Start(new ProcessStartInfo("open", $"-R \"{fullPath}\"") { UseShellExecute = false });
            else if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"") { UseShellExecute = false });
            else if (OperatingSystem.IsLinux())
                _ = RevealLinuxDesktopPathAsync(Path.GetFullPath(fullPath));
            else
                Process.Start(new ProcessStartInfo("xdg-open", Path.GetDirectoryName(fullPath) ?? fullPath) { UseShellExecute = false });
        }
        catch { }
    }

    [RelayCommand]
    private async Task OpenActiveInspectorFileInEditorAsync()
    {
        if (!IsFileViewerVisible || IsInspectorTextEditing || CurrentProject?.IsRemote == true ||
            ActiveInspectorFile is not { } file || !CanOpenChatCitation(file)) return;
        var range = file.LineRange?.TrimStart('L') ?? "";
        var end = range.IndexOfAny(['–', '-', ':']);
        if (end >= 0) range = range[..end];
        var line = int.TryParse(range, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var number) && number > 0 ? number : (int?)null;
        if (DetailsEditor == "WebStorm")
        {
            if (CaptureInspectorCopyScope() is not { } source || !string.IsNullOrEmpty(file.LineRange) && line is null) return;
            await OpenWebStormAsync(file.FullPath, line, file.Column, source);
            return;
        }
        OpenPathInConfiguredEditor(file.FullPath, line, file.Column);
    }

    public void OpenPathInConfiguredEditor(string fullPath, int? line = null, int? column = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return;
        if (DetailsEditor == "WebStorm")
        {
            _ = OpenWebStormAsync(fullPath, line, column, null);
            return;
        }
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var app = DetailsEditor switch
                {
                    "Rider" => "Rider",
                    "Finder" => "Finder",
                    _ => "Visual Studio Code"
                };
                Process.Start(new ProcessStartInfo("open", $"-a \"{app}\" \"{fullPath}\"") { UseShellExecute = false });
            }
            else if (OperatingSystem.IsLinux())
            {
                var path = Path.GetFullPath(fullPath);
                if (DetailsEditor == "Zed")
                {
                    _ = OpenInLinuxZedAsync(path);
                    return;
                }
                if (DetailsEditor == "VS Code")
                {
                    string[] arguments = Directory.Exists(path) ? ["--new-window", path] : [path];
                    if (line is > 0 && File.Exists(path) && !Path.GetFileName(path).Contains(':'))
                    {
                        var position = column is > 0 ? FormattableString.Invariant($":{line}:{column}") :
                            FormattableString.Invariant($":{line}");
                        var located = path + position;
                        if (!File.Exists(located) && !Directory.Exists(located))
                            arguments = ["--goto", located];
                    }
                    if (TryStartLinuxDesktopCommand("code", arguments)) return;
                }
                OpenLinuxDesktopResource(path);
            }
            else
            {
                Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
            }
        }
        catch { }
    }

    private static async Task RevealLinuxDesktopPathAsync(string path)
    {
        try
        {
            // Escape one segment at a time: a Linux backslash is part of a
            // filename, never a directory separator in a file URI.
            var uri = "file://" + string.Join('/', path.Split('/').Select(segment => Uri.EscapeDataString(segment)));
            using var reveal = StartLinuxDesktopCommand("gdbus",
                ["call", "--session", "--dest", "org.freedesktop.FileManager1",
                 "--object-path", "/org/freedesktop/FileManager1",
                 "--method", "org.freedesktop.FileManager1.ShowItems", "[\"" + uri + "\"]", ""], redirectOutput: true);
            if (reveal is not null)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    await Task.WhenAll(reveal.WaitForExitAsync(deadline.Token),
                        reveal.StandardOutput.ReadToEndAsync(deadline.Token),
                        reveal.StandardError.ReadToEndAsync(deadline.Token)).ConfigureAwait(false);
                    if (reveal.ExitCode == 0) return;
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested)
                {
                    try { if (!reveal.HasExited) reveal.Kill(entireProcessTree: true); }
                    catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or
            System.ComponentModel.Win32Exception or UnauthorizedAccessException or ArgumentException) { }

        try { OpenLinuxDesktopResource(Path.GetDirectoryName(path) ?? path); }
        catch (Exception error) when (error is IOException or InvalidOperationException or
            System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
    }

    private static void OpenLinuxDesktopResource(string resource) =>
        _ = TryStartLinuxDesktopCommand("xdg-open", [resource]);

    private static bool TryStartLinuxDesktopCommand(string command, IReadOnlyList<string> arguments)
    {
        using var launched = StartLinuxDesktopCommand(command, arguments);
        return launched is not null;
    }

    private static Process? StartLinuxDesktopCommand(string command, IReadOnlyList<string> arguments, bool redirectOutput = false)
    {
        if (!OperatingSystem.IsLinux()) return null;
        var start = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardOutput = redirectOutput,
            RedirectStandardError = redirectOutput
        };
        AppImageChildEnvironment.StripInherited(start.Environment, linux: true);
        // A GUI Electron application must not start as a Node.js process
        // just because the launcher inherited an Electron CLI setting.
        start.Environment.Remove("ELECTRON_RUN_AS_NODE");
        start.Environment.TryGetValue("PATH", out var path);
        // Process.Start may search the parent's PATH for a bare executable
        // name. Resolve from the cleaned child PATH, never from the mount.
        var candidates = (path ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Concat(new[] { "/usr/bin", "/bin" });
        foreach (var directory in candidates)
        {
            if (!Path.IsPathFullyQualified(directory)) continue;
            var executable = Path.Combine(directory, command);
            try
            {
                const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                if (!File.Exists(executable) || (File.GetUnixFileMode(executable) & execute) == 0) continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            start.FileName = executable;
            start.ArgumentList.Clear();
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            try { if (Process.Start(start) is { } launched) return launched; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        }
        return null;
    }

    public void MentionRelativePathInComposer(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return;
        var token = $"@{relativePath} ";
        if (string.IsNullOrEmpty(ComposerText))
            ComposerText = token;
        else if (ComposerText.EndsWith(' ') || ComposerText.EndsWith('\n'))
            ComposerText += token;
        else
            ComposerText += " " + token;
    }

    public void DeleteFileTreePath(FileTreeNode node)
    {
        if (node is null || string.IsNullOrWhiteSpace(node.FullPath)) return;
        try
        {
            if (node.IsDirectory && Directory.Exists(node.FullPath))
                Directory.Delete(node.FullPath, recursive: true);
            else if (!node.IsDirectory && File.Exists(node.FullPath))
                File.Delete(node.FullPath);
            EnsureFileTreeLoaded(forceRefresh: true);
        }
        catch (Exception error)
        {
            ShowInspectorFeedback(error.Message);
        }
    }
}
