using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private GitCommitReview? _selectedCommitReview;
    private CancellationTokenSource? _commitReviewRead;

    [ObservableProperty] private bool _isCommitReviewOpen;
    [ObservableProperty] private bool _isCommitReviewBusy;
    [ObservableProperty] private string _commitReviewInput = "";
    [ObservableProperty] private string _commitReviewRange = "";
    [ObservableProperty] private string _commitReviewPatch = "";
    [ObservableProperty] private string _commitReviewStatus = "";
    [ObservableProperty] private IReadOnlyList<GitFileDiffEntry> _commitReviewFiles = [];
    [ObservableProperty] private GitDiffFileVersions? _commitReviewVersions;

    partial void OnCommitReviewInputChanged(string value)
    {
        _ = value;
        var previous = _commitReviewRead;
        _commitReviewRead = null;
        previous?.Cancel();
        IsCommitReviewBusy = false;
        CommitReviewStatus = "";
        ClearCommitReviewContents();
    }

    internal void ToggleCommitReview()
    {
        if (IsCommitReviewOpen) { ResetCommitReview(); return; }
        if (DiffEntryStillCurrent()) IsCommitReviewOpen = true;
    }

    internal async Task ReviewHistoryCommitAsync(GitBranchHistoryCommit commit)
    {
        if (!DiffEntryStillCurrent() || !BranchHistoryCommits.Contains(commit)) return;
        IsCommitReviewOpen = true;
        CommitReviewInput = commit.Sha;
        await LoadCommitReviewAsync(file: null);
    }

    internal async Task LoadCommitReviewAsync(GitFileDiffEntry? file, bool metadataOnly = false)
    {
        if (!IsCommitReviewOpen || !DiffEntryStillCurrent()) return;
        var directory = InspectorWorkingDirectory;
        var context = ComposerContextId;
        var request = _diffRowsRequest;
        var input = CommitReviewInput.Trim();
        var expected = _selectedCommitReview;
        if (file is not null && (expected is null || !expected.Files.Contains(file))) return;
        _commitReviewRead?.Cancel();
        using var owner = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        owner.CancelAfter(TimeSpan.FromSeconds(8));
        _commitReviewRead = owner;
        IsCommitReviewBusy = true;
        CommitReviewVersions = null;
        CommitReviewStatus = "";
        if (file is null) ClearCommitReviewContents();
        try
        {
            if (file is not null && expected is not null)
            {
                var selected = await _gitWorkspace.ReadCommitReviewFileAsync(directory, expected, file, owner.Token);
                if (!Matches()) return;
                if (selected is null) { CommitReviewStatus = UiText.T("无法读取此提交的差异。"); return; }
                CommitReviewPatch = selected.Patch;
                CommitReviewVersions = selected.Versions;
                return;
            }

            var review = metadataOnly
                ? await _gitWorkspace.ReadCommitReviewMetadataAsync(directory, input, owner.Token)
                : await _gitWorkspace.ReadCommitReviewAsync(directory, input, owner.Token);
            if (!Matches()) return;
            if (review is null)
            {
                CommitReviewStatus = UiText.T(metadataOnly
                    ? "无法列出根提交文件。请输入本机根提交的完整 ID。"
                    : "无法读取此提交。请输入已有的完整提交 ID。");
                return;
            }
            _selectedCommitReview = review;
            CommitReviewRange = $"{review.Base} → {review.Head}";
            CommitReviewFiles = review.Files;
            CommitReviewPatch = review.Patch;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if (Matches()) CommitReviewStatus = UiText.T("无法读取此提交的差异。");
        }
        finally
        {
            if (ReferenceEquals(_commitReviewRead, owner))
            {
                _commitReviewRead = null;
                IsCommitReviewBusy = false;
            }
        }

        bool Matches() => ReferenceEquals(_commitReviewRead, owner) && IsCommitReviewOpen && DiffEntryStillCurrent() &&
            _diffRowsRequest == request && ComposerContextId == context && CommitReviewInput.Trim() == input &&
            ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, directory);
    }

    private void ResetCommitReview()
    {
        var previous = _commitReviewRead;
        _commitReviewRead = null;
        previous?.Cancel();
        IsCommitReviewOpen = IsCommitReviewBusy = false;
        CommitReviewInput = "";
        CommitReviewStatus = "";
        ClearCommitReviewContents();
    }

    private void ClearCommitReviewContents()
    {
        _selectedCommitReview = null;
        CommitReviewRange = CommitReviewPatch = "";
        CommitReviewFiles = [];
        CommitReviewVersions = null;
    }
}
