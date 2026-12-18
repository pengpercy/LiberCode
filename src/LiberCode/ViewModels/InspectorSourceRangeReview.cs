using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record RangeReviewDraft(Guid Id, ProjectOption Project, InlineFileReference File, string Context,
        string Checkout, string Identity, long Visit, int First, int Last, string Source, int Revision);

    private RangeReviewDraft? _rangeReview;
    private bool _rangeReviewReloading;
    private bool _rangeReviewAttaching;
    private int _rangeReviewReloadRevision;
    [ObservableProperty] private string _sourceRangeReviewFirst = "";
    [ObservableProperty] private string _sourceRangeReviewLast = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSourceRangeReviewTextForm), nameof(CanAttachSourcePatchReview))]
    private string _sourceRangeReviewText = "";
    [ObservableProperty] private string _sourceRangeReviewStatus = "";

    public bool CanStartSourceRangeReview => IsRightPanelOpen && IsFilesTab && IsFileViewerVisible &&
        CurrentProject is { IsRemote: false } && !IsInspectorTextEditing && !_rangeReviewReloading &&
        InspectorSourceViewportReady && _reviewSnapshot is not null;
    public bool HasSourceRangeReview => _rangeReview is not null;
    public bool HasSourceRangeReviewTextForm => HasSourceRangeReview || SourceRangeReviewText.Length > 0;
    public bool CanCopySourceRangeReview => CurrentRangeReview(_rangeReview);
    public bool ShowsSourcePatchReviewAttachment => _rangeReview is { } draft &&
        string.Equals(Path.GetExtension(draft.File.FullPath), ".diff", StringComparison.OrdinalIgnoreCase);
    public bool CanAttachSourcePatchReview => ShowsSourcePatchReviewAttachment && !_rangeReviewAttaching &&
        CurrentRangeReview(_rangeReview) && !string.IsNullOrWhiteSpace(SourceRangeReviewText);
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
        OnPropertyChanged(nameof(ShowsSourcePatchReviewAttachment));
        OnPropertyChanged(nameof(CanAttachSourcePatchReview));
        OnPropertyChanged(nameof(CanReloadSourceRangeReview));
        OnPropertyChanged(nameof(SourceRangeReviewLabel));
    }

    internal async Task AttachSourcePatchReviewAsync(Func<bool> mounted)
    {
        if (!CanAttachSourcePatchReview || !mounted() || _rangeReview is not { } draft ||
            PersistentEngine is not { } store || ActiveThread is not { ImportedConversation: null } thread ||
            ComposerContextId != thread.ThreadId || !CanOwnDraftReview(thread) || CaptureFileReview() is not { } review ||
            FileReviewComment.Create(review.RelativePath, review.Source, draft.First, draft.Last, SourceRangeReviewText) is not { } comment ||
            comment.Source.Length is 0 or > 16_384) return;

        var editorText = SourceRangeReviewText;
        var original = ComposerText;
        bool Current() => mounted() && ReferenceEquals(draft, _rangeReview) && CurrentRangeReview(draft) &&
            ReferenceEquals(thread, ActiveThread) && CanOwnDraftReview(thread) && ComposerContextId == thread.ThreadId &&
            SourceRangeReviewText == editorText && ComposerText == original && review.Current();
        void Refuse()
        {
            if (Current()) SourceRangeReviewStatus = UiText.T("未保存备注，当前草稿及输入已保留。");
        }

        _rangeReviewAttaching = true;
        NotifySourceRangeReview();
        try
        {
            if (!await review.Revalidate(_hostLifetime.Token) || !Current())
            {
                Refuse();
                return;
            }
            var id = Guid.NewGuid().ToString("N");
            var label = ComposerContextPresentation.SanitizeLabel(Path.GetFileName(comment.FilePath), "diff");
            var marker = FormattableString.Invariant($"[{label} {comment.Range}](t3-context://v1/review-comment/review-comment_{id})");
            var lead = original.Length != 0 && !char.IsWhiteSpace(original[^1]);
            var scope = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0',
                new[] { "source-patch-range", draft.Project.Id, draft.Checkout, comment.FilePath, draft.Identity, comment.Range, comment.Source })))).ToLowerInvariant();
            var reference = new ComposerReviewDraftReference(id, scope, marker, comment.FilePath,
                SentReviewChip.SourceRangePrefix + comment.Range, comment.Text, comment.Source, lead, 0);
            var body = original + (lead ? " " : "") + marker + " ";
            if (CaptureReviewDraftInput(store, thread.ThreadId, original) is not { } snapshot ||
                !store.TrySaveReviewDraftReference(thread.ThreadId, snapshot.Guard, body, reference, null,
                    snapshot.Reply, snapshot.Files, snapshot.PendingBody))
            {
                Refuse();
                return;
            }
            ApplyReviewDraftBody(thread.ThreadId, body);
            ClearSourceRangeReview();
            SourceRangeReviewStatus = UiText.T("已将文件评审备注添加到草稿。");
        }
        catch (DbException) { Refuse(); }
        finally
        {
            _rangeReviewAttaching = false;
            NotifySourceRangeReview();
        }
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
