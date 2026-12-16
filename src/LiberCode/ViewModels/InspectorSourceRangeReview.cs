using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record RangeReviewDraft(Guid Id, ProjectOption Project, InlineFileReference File, string Context,
        string Checkout, string Identity, long Visit, int First, int Last, string Source, int Revision);

    private RangeReviewDraft? _rangeReview;
    private bool _rangeReviewReloading;
    private int _rangeReviewReloadRevision;
    [ObservableProperty] private string _sourceRangeReviewFirst = "";
    [ObservableProperty] private string _sourceRangeReviewLast = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSourceRangeReviewTextForm))]
    private string _sourceRangeReviewText = "";
    [ObservableProperty] private string _sourceRangeReviewStatus = "";

    public bool CanStartSourceRangeReview => IsRightPanelOpen && IsFilesTab && IsFileViewerVisible &&
        CurrentProject is { IsRemote: false } && !IsInspectorTextEditing && !_rangeReviewReloading &&
        InspectorSourceViewportReady && _reviewSnapshot is not null;
    public bool HasSourceRangeReview => _rangeReview is not null;
    public bool HasSourceRangeReviewTextForm => HasSourceRangeReview || SourceRangeReviewText.Length > 0;
    public bool CanCopySourceRangeReview => CurrentRangeReview(_rangeReview);
    public bool CanReloadSourceRangeReview => !_rangeReviewReloading && OwnsRangeReview(_rangeReview);
    public string SourceRangeReviewLabel => _rangeReview is { } draft
        ? FormattableString.Invariant($"L{draft.First} to L{draft.Last}") : "";

    [RelayCommand]
    private void StartSourceRangeReview()
    {
        if (!CanStartSourceRangeReview || !int.TryParse(SourceRangeReviewFirst, NumberStyles.None, CultureInfo.InvariantCulture, out var first) ||
            !int.TryParse(SourceRangeReviewLast, NumberStyles.None, CultureInfo.InvariantCulture, out var last) ||
            first >= last || CaptureFileReview() is not { } review || !review.Current() ||
            CaptureInspectorCopyScope() is not { } scope || _reviewSnapshot is not { } snapshot ||
            FileReviewRangeRelocation.Relocate(review.Source, review.Source, first, last) is null)
        {
            SourceRangeReviewStatus = UiText.T("请选择当前文件中唯一的有效行范围。");
            return;
        }

        _rangeReview = new(Guid.NewGuid(), scope.Project, scope.File, scope.Context, scope.Checkout, snapshot.Version.Identity,
            ComposerDraftVisit, first, last, review.Source, _fileRequest);
        SourceRangeReviewText = SourceRangeReviewStatus = "";
        NotifySourceRangeReview();
    }

    private bool OwnsRangeReview(RangeReviewDraft? draft) =>
        draft is not null && IsRightPanelOpen && IsFilesTab && IsFileViewerVisible &&
        !IsInspectorTextEditing && !IsOrchestrationClosing &&
        ComposerDraftVisit == draft.Visit && CaptureInspectorCopyScope() is { } scope &&
        ReferenceEquals(scope.Project, draft.Project) && ReferenceEquals(scope.File, draft.File) &&
        scope.Context == draft.Context && ProjectWorkspace.PathComparer.Equals(scope.Checkout, draft.Checkout);

    private bool CurrentRangeReview(RangeReviewDraft? draft) =>
        OwnsRangeReview(draft) && !_rangeReviewReloading && draft!.Revision == _fileRequest &&
        ReferenceEquals(draft.Source, InspectorSelectableSource) && _reviewSnapshot?.Version.Identity == draft.Identity;

    [RelayCommand]
    private void ReloadSourceRangeReview()
    {
        if (!CanReloadSourceRangeReview || _rangeReview is not { } draft) return;
        _rangeReviewReloading = true;
        _rangeReviewReloadRevision = _fileRequest + 1;
        SourceRangeReviewStatus = UiText.T("正在核对评审范围…");
        ReloadInspectorFilePreview(draft.File);
        NotifySourceRangeReview();
    }

    private void UpdateSourceRangeReviewAfterLoad()
    {
        if (!_rangeReviewReloading)
        {
            if (_rangeReview is not null && !CurrentRangeReview(_rangeReview)) ClearSourceRangeReview();
            NotifySourceRangeReview();
            return;
        }
        _rangeReviewReloading = false;
        if (_rangeReview is { } draft && _rangeReviewReloadRevision == _fileRequest && OwnsRangeReview(draft) &&
            _reviewSnapshot?.Version.Identity == draft.Identity && InspectorSelectableSource is { } updated &&
            FileReviewRangeRelocation.Relocate(draft.Source, updated, draft.First, draft.Last) is { } range)
        {
            _rangeReview = draft with { First = range.First, Last = range.Last, Source = updated, Revision = _fileRequest };
            SourceRangeReviewStatus = "";
        }
        else
        {
            _rangeReview = null;
            // Preserve the typed text for manual recovery; never copy a stale range.
            SourceRangeReviewStatus = UiText.T("无法确认评审范围，未移动备注。");
        }
        NotifySourceRangeReview();
    }

    [RelayCommand]
    private void ClearSourceRangeReview()
    {
        _rangeReview = null;
        _rangeReviewReloading = false;
        SourceRangeReviewFirst = SourceRangeReviewLast = SourceRangeReviewText = SourceRangeReviewStatus = "";
        NotifySourceRangeReview();
    }

    private void NotifySourceRangeReview()
    {
        OnPropertyChanged(nameof(CanStartSourceRangeReview));
        OnPropertyChanged(nameof(HasSourceRangeReview));
        OnPropertyChanged(nameof(HasSourceRangeReviewTextForm));
        OnPropertyChanged(nameof(CanCopySourceRangeReview));
        OnPropertyChanged(nameof(CanReloadSourceRangeReview));
        OnPropertyChanged(nameof(SourceRangeReviewLabel));
    }

    internal async Task<bool> CopySourceRangeReviewAsync(Func<bool> mounted, Func<string, Task<bool>> clipboard)
    {
        var draft = _rangeReview;
        var text = SourceRangeReviewText;
        if (draft is null || !mounted() || !CurrentRangeReview(draft) || CaptureFileReview() is not { } review ||
            FileReviewComment.Create(review.RelativePath, review.Source, draft.First, draft.Last, text) is not { } comment ||
            !await review.Revalidate(_hostLifetime.Token) || !review.Current() ||
            !mounted() || !ReferenceEquals(draft, _rangeReview) || !CurrentRangeReview(draft) ||
            SourceRangeReviewText != text || !TryBeginInspectorCopy()) return false;
        try { return await clipboard(comment.ToMarkdown()); }
        finally { CopyingInspectorContents = false; }
    }
}
