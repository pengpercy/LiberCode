using System.Globalization;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Integrations;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed record GitLabInspectorRow(GitLabReviewItem Item)
{
    public bool HasDescription { get; init; }
    public string Title => Item.Title;
    public string Reference => (Item.Kind == GitLabReviewKind.Issue ? "#" : "!") + Item.Number;
    public string Kind => UiText.T(Item.Kind == GitLabReviewKind.Issue ? "GitLab 议题" : "合并请求");
    public string Labels => string.Join(" · ", Item.Labels);
    public string Owner => string.Join(", ", Item.Assignees);
    public bool ShowForkBadge => Item.IsCrossRepository;
    public bool IsMergeRequest => Item.Kind == GitLabReviewKind.MergeRequest;
    public bool CanReadReviewers => IsMergeRequest && !ShowForkBadge && !Item.IsMerged;
    public string ForkBadge => UiText.T("来自派生仓库");
    public string Badge => Item.IsMerged ? UiText.T("已合并") : Item.Draft ? UiText.T("草稿") : Item.NeedsTriage ? UiText.T("待分类") : "";
}

public sealed partial class MainWindowViewModel
{
    private sealed record GitLabPanelScope(ProjectOption Project, string Checkout);
    private GitLabReviewService _inspectorGitLab = new();
    private GitLabPanelScope? _gitLabPanelScope;
    private GitLabCheckout? _gitLabConsent;
    private CancellationTokenSource? _gitLabPanelWork;
    private CancellationTokenSource? _gitLabDetailWork;
    private GitLabInspectorRow? _gitLabDetailRow;
    private IReadOnlyList<GitLabInspectorRow> _gitLabAllRows = [];
    private readonly Dictionary<string, DateTimeOffset> _gitLabRetryUntil = new(StringComparer.Ordinal);
    private Func<DateTimeOffset> _gitLabClock = () => DateTimeOffset.UtcNow;

    public bool IsGitLabTab => ActiveRightPanelTab == "GitLab";
    public bool CanReadGitLab => _gitLabConsent is not null && !GitLabBusy;
    public bool HasGitLabConsent => _gitLabConsent is not null;
    public string GitLabEndpoint => _gitLabConsent?.DisplayEndpoint ?? "";
    [ObservableProperty] private string _gitLabToken = "";
    [ObservableProperty] private string _gitLabStatus = "";
    public bool HasGitLabProjectMergeStrategiesStatus => GitLabProjectMergeStrategiesStatus.Length > 0;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasGitLabProjectMergeStrategiesStatus))]
    private string _gitLabProjectMergeStrategiesStatus = "";
    public bool HasGitLabMergeRequestPermissionsStatus => GitLabMergeRequestPermissionsStatus.Length > 0;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasGitLabMergeRequestPermissionsStatus))]
    private string _gitLabMergeRequestPermissionsStatus = "";
    [ObservableProperty] private string _gitLabSearch = "";
    [ObservableProperty] private bool _gitLabOnlyTriage;
    [ObservableProperty] private bool _gitLabBusy;
    [ObservableProperty] private IReadOnlyList<GitLabInspectorRow> _gitLabRows = [];

    partial void OnGitLabSearchChanged(string value) => FilterGitLabRows();
    partial void OnGitLabOnlyTriageChanged(bool value) => FilterGitLabRows();
    partial void OnGitLabBusyChanged(bool value) => OnPropertyChanged(nameof(CanReadGitLab));

    private static string FormatGitLabProjectStrategy(bool? allowed) => UiText.T(allowed switch
    {
        true => "允许",
        false => "不允许",
        null => "未知"
    });

    private void FilterGitLabRows()
    {
        var term = GitLabSearch.Trim();
        GitLabReviewKind? kind = term.Length == 0 ? null : term[0] switch
        {
            '#' => GitLabReviewKind.Issue,
            '!' => GitLabReviewKind.MergeRequest,
            _ => null
        };
        if (kind.HasValue) term = term[1..].Trim();
        var numeric = term.Length > 0 && term.All(char.IsAsciiDigit);
        var validNumber = int.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out var number);
        GitLabRows = _gitLabAllRows.Where(row => !GitLabOnlyTriage || row.Item.NeedsTriage)
            .Where(row => kind is null || row.Item.Kind == kind.Value)
            .Where(row => numeric
                ? validNumber && row.Item.Number == number
                : term.Length == 0 || row.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    row.Reference.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    row.Labels.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    row.Owner.Contains(term, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (_gitLabDetailRow is { } selected && !GitLabRows.Any(row => ReferenceEquals(row, selected)))
            ClearGitLabMergePermissions();
        if (_gitLabReviewerRow is { } roster && !GitLabRows.Any(row => ReferenceEquals(row, roster)))
            ClearGitLabReviewers();
    }

    internal string? ReadGitLabDescription(GitLabInspectorRow row)
    {
        if (!CanReadGitLab || _gitLabPanelScope is not { } scope || !OwnsGitLabScope(scope) ||
            _gitLabConsent is not { } consent || !_gitLabAllRows.Any(item => ReferenceEquals(item, row)) ||
            !GitLabRows.Any(item => ReferenceEquals(item, row))) return null;
        return _inspectorGitLab.SnapshotDescription(consent, row.Item);
    }

    private void ClearGitLabMergePermissions()
    {
        _gitLabDetailRow = null;
        _gitLabDetailWork?.Cancel();
        _gitLabDetailWork = null;
        GitLabMergeRequestPermissionsStatus = "";
    }

    private GitLabPanelScope? CurrentGitLabScope() =>
        !IsStaticPreview && !IsImportedPreview && IsRightPanelOpen && IsGitLabTab &&
        CurrentProject is { IsRemote: false, IsArchived: false } project &&
        Path.IsPathFullyQualified(InspectorWorkingDirectory)
            ? new(project, InspectorWorkingDirectory) : null;

    private bool OwnsGitLabScope(GitLabPanelScope scope) => CurrentGitLabScope() is { } current &&
        ReferenceEquals(current.Project, scope.Project) && ProjectWorkspace.PathComparer.Equals(current.Checkout, scope.Checkout);

    private void RefreshGitLabScope()
    {
        if (_gitLabPanelScope is { } old && !OwnsGitLabScope(old)) ResetGitLabPanel();
    }

    private void SetGitLabConsent(GitLabCheckout? target)
    {
        if (!ReferenceEquals(_gitLabConsent, target)) GitLabProjectMergeStrategiesStatus = "";
        if (!ReferenceEquals(_gitLabConsent, target)) ClearGitLabReviewers();
        _gitLabConsent = target;
        OnPropertyChanged(nameof(HasGitLabConsent));
        OnPropertyChanged(nameof(CanReadGitLab));
        OnPropertyChanged(nameof(GitLabEndpoint));
    }

    private void ResetGitLabPanel()
    {
        var work = _gitLabPanelWork;
        _gitLabPanelWork = null;
        work?.Cancel();
        ClearGitLabMergePermissions();
        ClearGitLabReviewers();
        _gitLabPanelScope = null;
        SetGitLabConsent(null);
        GitLabToken = "";
        GitLabBusy = false;
        GitLabStatus = "";
        _gitLabAllRows = [];
        GitLabSearch = "";
        GitLabOnlyTriage = false;
        GitLabRows = [];
    }

    [RelayCommand]
    private async Task IdentifyGitLabProject()
    {
        ResetGitLabPanel();
        if (CurrentGitLabScope() is not { } scope)
        {
            GitLabStatus = UiText.T("请先打开本机未归档 Git 项目的工作区。");
            return;
        }

        using var work = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _gitLabPanelWork = work;
        _gitLabPanelScope = scope;
        GitLabBusy = true;
        GitLabStatus = UiText.T("正在识别本机仓库…");
        try
        {
            var identified = await Task.Run(() => GitLabReviewService.IdentifyAsync(scope.Checkout, work.Token), work.Token);
            if (_gitLabPanelWork != work || !OwnsGitLabScope(scope)) return;
            SetGitLabConsent(identified);
            GitLabStatus = identified is null
                ? UiText.T("无法确认此工作区唯一的 GitLab.com origin。未发送网络请求。") : "";
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        finally
        {
            if (_gitLabPanelWork == work)
            {
                _gitLabPanelWork = null;
                GitLabBusy = false;
            }
        }
    }

    private async Task<bool> GitLabReadIsCoolingDownAsync(GitLabPanelScope scope, GitLabCheckout consent)
    {
        if (_gitLabRetryUntil.TryGetValue(consent.DisplayEndpoint, out var retryAt))
        {
            var remaining = retryAt - _gitLabClock();
            if (remaining > TimeSpan.Zero)
            {
                // The cooldown never excuses rechecking a locally changed
                // origin. This is a Git-only read, not another HTTP request.
                bool current;
                try
                {
                    current = await Task.Run(() => GitLabReviewService.IsCurrentAsync(consent, _hostLifetime.Token));
                }
                catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { return true; }
                if (!OwnsGitLabScope(scope) || !ReferenceEquals(_gitLabConsent, consent)) return true;
                if (!current)
                {
                    SetGitLabConsent(null);
                    GitLabToken = "";
                    ClearGitLabMergePermissions();
                    GitLabRows = _gitLabAllRows = [];
                    GitLabStatus = UiText.T("项目的 GitLab origin 已更改，请重新识别。");
                    return true;
                }
                GitLabStatus = FormatGitLabRetryDelay(remaining);
                return true;
            }
            _gitLabRetryUntil.Remove(consent.DisplayEndpoint);
        }

        return false;
    }

    [RelayCommand]
    private async Task ReadGitLabProject(string? mode)
    {
        if (_gitLabPanelScope is not { } scope || _gitLabConsent is not { } consent || !CanReadGitLab || !OwnsGitLabScope(scope))
        {
            ResetGitLabPanel();
            return;
        }
        if (await GitLabReadIsCoolingDownAsync(scope, consent)) return;
        if (!CanReadGitLab || !OwnsGitLabScope(scope) || !ReferenceEquals(_gitLabConsent, consent)) return;

        var mergedOnly = mode == "Merged";
        var tokenInput = GitLabToken.Trim();
        GitLabToken = "";
        ClearGitLabMergePermissions();
        ClearGitLabReviewers();
        GitLabRows = _gitLabAllRows = [];
        GitLabProjectMergeStrategiesStatus = "";
        GitLabStatus = UiText.T("正在读取 GitLab…");
        using var work = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _gitLabPanelWork = work;
        GitLabBusy = true;

        try
        {
            var data = await Task.Run(() => _inspectorGitLab.ReadAsync(consent, tokenInput, work.Token, mergedOnly), work.Token);
            if (_gitLabPanelWork != work || !OwnsGitLabScope(scope)) return;
            _gitLabAllRows = data.Items.OrderByDescending(item => item.NeedsTriage).Select(item => new GitLabInspectorRow(item)
            {
                HasDescription = _inspectorGitLab.SnapshotDescription(consent, item) is not null
            }).ToArray();
            FilterGitLabRows();
            GitLabProjectMergeStrategiesStatus = data.MergeStrategies is { } strategy
                ? string.Format(UiText.T("项目合并方式 · 合并提交：{0} · 压缩：{1} · 变基式：{2}"),
                    FormatGitLabProjectStrategy(strategy.Merge), FormatGitLabProjectStrategy(strategy.Squash),
                    FormatGitLabProjectStrategy(strategy.Rebase))
                : "";
            GitLabStatus = mergedOnly
                ? UiText.T(data.Items.Count == 0 ? "此项目没有已合并的合并请求。" : "已读取最近的已合并请求，每次最多 20 条。")
                : UiText.T(data.Items.Count == 0 ? "此项目没有打开的议题或合并请求。"
                : data.MayHaveMore ? "已读取最近的议题和合并请求，每类最多 20 条。" : "只读列表已更新。");
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (_gitLabPanelWork != work || !OwnsGitLabScope(scope)) return;
            SetGitLabReadError(error as GitLabReadException, consent);
            if (error is GitLabReadException { Failure: GitLabReadFailure.ScopeChanged }) SetGitLabConsent(null);
        }
        finally
        {
            if (_gitLabPanelWork == work)
            {
                _gitLabPanelWork = null;
                GitLabBusy = false;
            }
        }
    }

    private void SetGitLabReadError(GitLabReadException? failure, GitLabCheckout consent)
    {
        if (failure is { Failure: GitLabReadFailure.RateLimited, RetryAfter: { } delay })
        {
            var now = _gitLabClock();
            foreach (var expired in _gitLabRetryUntil.Where(item => item.Value <= now).Select(item => item.Key).ToArray())
                _gitLabRetryUntil.Remove(expired);
            if (_gitLabRetryUntil.Count >= 128 && !_gitLabRetryUntil.ContainsKey(consent.DisplayEndpoint))
                _gitLabRetryUntil.Remove(_gitLabRetryUntil.Keys.First());
            _gitLabRetryUntil[consent.DisplayEndpoint] = now + delay;
            GitLabStatus = FormatGitLabRetryDelay(delay);
        }
        else GitLabStatus = UiText.T(failure?.Failure switch
        {
            GitLabReadFailure.ScopeChanged => "项目的 GitLab origin 已更改，请重新识别。",
            GitLabReadFailure.InvalidToken => "GitLab 令牌格式无效。",
            GitLabReadFailure.AuthenticationRequired => "GitLab 未接受身份验证。请提供有效的只读令牌再试。",
            GitLabReadFailure.AccessDenied => "无法读取此项目。私有项目需要此项目的只读令牌。",
            GitLabReadFailure.RateLimited => "GitLab 请求过于频繁，请稍后手动重试。",
            GitLabReadFailure.UnexpectedResponse => "GitLab 返回了无法确认归属的结果或重定向，未显示数据。",
            _ => "无法读取 GitLab。请稍后重试。"
        });
    }

    [RelayCommand]
    private async Task ReadGitLabMergeRequestPermissions(GitLabInspectorRow? row)
    {
        if (row is not { IsMergeRequest: true } || _gitLabPanelScope is not { } scope ||
            _gitLabConsent is not { } consent || !CanReadGitLab || !OwnsSelection()) return;
        if (await GitLabReadIsCoolingDownAsync(scope, consent) || !CanReadGitLab || !OwnsSelection()) return;

        var tokenInput = GitLabToken.Trim();
        GitLabToken = "";
        ClearGitLabMergePermissions();
        using var work = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _gitLabPanelWork = _gitLabDetailWork = work;
        _gitLabDetailRow = row;
        GitLabBusy = true;
        GitLabStatus = UiText.T("正在读取 GitLab…");
        try
        {
            var permissions = await Task.Run(() =>
                _inspectorGitLab.ReadMergeRequestPermissionsAsync(consent, row.Item, tokenInput, work.Token), work.Token);
            if (_gitLabPanelWork != work || !OwnsSelection() || !ReferenceEquals(_gitLabDetailRow, row)) return;
            var merge = UiText.T(permissions.ViewerCanMerge switch
            {
                true => "可以合并",
                false => "无合并权限",
                _ => "合并权限未知"
            });
            var labels = UiText.T(permissions.ViewerCanEditLabels switch
            {
                true => "可以编辑标签",
                false => "无标签编辑权限",
                _ => "标签编辑权限未知"
            });
            var source = !row.Item.IsMerged ? "" : " · " + UiText.T(permissions.ViewerCanDeleteBranch switch
            {
                true => "GitLab 允许删除源分支",
                false => "GitLab 不允许删除源分支",
                _ => "源分支删除权限未知"
            });
            GitLabMergeRequestPermissionsStatus = $"{row.Reference} · {merge} · {labels}{source}";
            GitLabStatus = "";
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (_gitLabPanelWork != work || !OwnsSelection() || !ReferenceEquals(_gitLabDetailRow, row)) return;
            if (error is GitLabReadException { Failure: GitLabReadFailure.ScopeChanged }) ResetGitLabPanel();
            SetGitLabReadError(error as GitLabReadException, consent);
        }
        finally
        {
            if (_gitLabDetailWork == work) _gitLabDetailWork = null;
            if (_gitLabPanelWork == work)
            {
                _gitLabPanelWork = null;
                GitLabBusy = false;
            }
        }

        bool OwnsSelection() => OwnsGitLabScope(scope) && ReferenceEquals(_gitLabConsent, consent) &&
            _gitLabAllRows.Any(item => ReferenceEquals(item, row)) && GitLabRows.Any(item => ReferenceEquals(item, row));
    }

    private static string FormatGitLabRetryDelay(TimeSpan remaining) =>
        string.Format(UiText.T("GitLab 请求过于频繁。请至少等 {0} 秒后重试。"), Math.Ceiling(remaining.TotalSeconds));

    [RelayCommand]
    private async Task OpenGitLabItem(GitLabInspectorRow? row)
    {
        if (row is null || _gitLabPanelScope is not { } scope || _gitLabConsent is not { } consent ||
            !OwnsGitLabScope(scope) || !_gitLabAllRows.Any(item => ReferenceEquals(item, row))) return;
        try
        {
            if (!await Task.Run(() => GitLabReviewService.IsCurrentAsync(consent, _hostLifetime.Token), _hostLifetime.Token) ||
                !OwnsGitLabScope(scope) || !ReferenceEquals(_gitLabConsent, consent) ||
                !_gitLabAllRows.Any(item => ReferenceEquals(item, row))) return;
            // The adapter has already proved the URL and constructs it from the authorized project and confirmed iid.
            Process.Start(new ProcessStartInfo(row.Item.Url) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException) { }
    }
}
