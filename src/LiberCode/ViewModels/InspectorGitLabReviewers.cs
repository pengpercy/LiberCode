using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Integrations;

namespace LiberCode.ViewModels;

public sealed record GitLabReviewerDisplay(string Login, bool IsRequested)
{
    public string RequestedLabel => UiText.T("已请求审阅");
}

public sealed partial class MainWindowViewModel
{
    private GitLabInspectorRow? _gitLabReviewerRow;
    private CancellationTokenSource? _gitLabReviewerWork;
    [ObservableProperty] private IReadOnlyList<GitLabReviewerDisplay> _gitLabReviewerRows = [];
    [ObservableProperty] private string _gitLabReviewerSearch = "";
    [ObservableProperty] private string _gitLabReviewerTitle = "";
    [ObservableProperty] private bool _hasGitLabReviewerRoster;
    [ObservableProperty] private bool _gitLabReviewerRosterTruncated;

    private void ClearGitLabReviewers()
    {
        var work = _gitLabReviewerWork;
        _gitLabReviewerWork = null;
        _gitLabReviewerRow = null;
        work?.Cancel();
        HasGitLabReviewerRoster = false;
        GitLabReviewerSearch = "";
        GitLabReviewerTitle = "";
        GitLabReviewerRows = [];
        GitLabReviewerRosterTruncated = false;
    }

    [RelayCommand]
    private Task ReadGitLabReviewerRoster(GitLabInspectorRow? row) => LoadGitLabReviewerRoster(row, search: false);

    [RelayCommand]
    private Task SearchGitLabReviewerRoster() => LoadGitLabReviewerRoster(_gitLabReviewerRow, search: true);

    private async Task LoadGitLabReviewerRoster(GitLabInspectorRow? row, bool search)
    {
        if (row is not { CanReadReviewers: true } || _gitLabPanelScope is not { } scope ||
            _gitLabConsent is not { } consent || !CanReadGitLab || !OwnsRow() ||
            search && !ReferenceEquals(_gitLabReviewerRow, row)) return;
        var query = search ? GitLabReviewerSearch.Trim() : "";
        if (await GitLabReadIsCoolingDownAsync(scope, consent) || !CanReadGitLab || !OwnsRow() ||
            search && (!ReferenceEquals(_gitLabReviewerRow, row) || GitLabReviewerSearch.Trim() != query)) return;
        var token = GitLabToken.Trim();
        GitLabToken = "";
        if (!search) ClearGitLabReviewers();
        _gitLabReviewerRow = row;
        GitLabReviewerTitle = string.Format(UiText.T("{0} 的审阅者"), row.Reference);
        HasGitLabReviewerRoster = true;
        GitLabReviewerRows = [];
        GitLabReviewerRosterTruncated = false;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _gitLabPanelWork = _gitLabReviewerWork = work;
        GitLabBusy = true;
        GitLabStatus = UiText.T("正在读取 GitLab…");
        try
        {
            var roster = await Task.Run(() => _inspectorGitLab.ListMergeRequestReviewerCandidatesAsync(
                consent, row.Item, token, work.Token, query), work.Token);
            if (!OwnsRequest()) return;
            GitLabReviewerRows = roster.Candidates.Select(candidate => new GitLabReviewerDisplay(candidate.Login, candidate.IsRequested)).ToArray();
            GitLabReviewerRosterTruncated = roster.Truncated;
            GitLabStatus = "";
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!OwnsRequest()) return;
            if (error is GitLabReadException { Failure: GitLabReadFailure.ScopeChanged }) ResetGitLabPanel();
            else SetGitLabReadError(error as GitLabReadException, consent);
        }
        finally
        {
            if (ReferenceEquals(_gitLabReviewerWork, work)) _gitLabReviewerWork = null;
            if (ReferenceEquals(_gitLabPanelWork, work))
            {
                _gitLabPanelWork = null;
                GitLabBusy = false;
                if (!OwnsRow()) GitLabStatus = "";
            }
        }

        bool OwnsRow() => OwnsGitLabScope(scope) && ReferenceEquals(_gitLabConsent, consent) &&
            _gitLabAllRows.Any(candidate => ReferenceEquals(candidate, row)) && GitLabRows.Any(candidate => ReferenceEquals(candidate, row));
        bool OwnsRequest() => ReferenceEquals(_gitLabReviewerWork, work) && ReferenceEquals(_gitLabPanelWork, work) &&
            ReferenceEquals(_gitLabReviewerRow, row) && OwnsRow();
    }
}
