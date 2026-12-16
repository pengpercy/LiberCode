using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record SourceLineReviewOwner(ProjectOption Project, InlineFileReference File, string Context,
        string Checkout, string FileIdentity, long Visit, int Line, string LineText);

    private SourceLineReviewOwner? _sourceLineReviewOwner;
    private string _sourceLineReviewText = "";

    public bool HasSourceLineReview => SourceLineReviewIsCurrent();
    public int? SourceLineReviewLine => HasSourceLineReview ? _sourceLineReviewOwner?.Line : null;

    public string SourceLineReviewText
    {
        get => _sourceLineReviewText;
        set
        {
            if (!SourceLineReviewIsCurrent() || value is null || value.Length > 4000 || value.Contains('\0')) return;
            SetProperty(ref _sourceLineReviewText, value);
        }
    }

    internal bool CanOpenSourceLineReview(InspectorFileLine row) =>
        row.SourceRevision == _fileRequest && row.Number is > 0 and <= 200 &&
        CaptureFileReview() is not null && row.Number <= InspectorReviewLineCount();

    internal bool OwnsSourceLineReviewRow(InspectorFileLine row) =>
        row.SourceRevision == _fileRequest && _sourceLineReviewOwner?.Line == row.Number &&
        SourceLineReviewIsCurrent();

    internal bool TryOpenSourceLineReview(InspectorFileLine row)
    {
        if (!CanOpenSourceLineReview(row) || CaptureInspectorCopyScope() is not { } scope ||
            _reviewSnapshot is not { } snapshot || InspectorSelectableSource is not { } source)
            return false;
        var lines = PreviewTextDecoder.SplitSourceLines(source);
        var next = new SourceLineReviewOwner(scope.Project, scope.File, scope.Context, scope.Checkout,
            snapshot.Version.Identity, ComposerDraftVisit, row.Number, lines[row.Number - 1]);
        if (_sourceLineReviewOwner == next) return true;
        _sourceLineReviewOwner = next;
        _sourceLineReviewText = "";
        NotifySourceLineReview();
        return true;
    }

    [RelayCommand]
    private void CancelSourceLineReview()
    {
        if (_sourceLineReviewOwner is null) return;
        _sourceLineReviewOwner = null;
        _sourceLineReviewText = "";
        NotifySourceLineReview();
    }

    internal async Task<bool> CopySourceLineReviewAsync(Func<string, Task<bool>> writeClipboard)
    {
        if (!SourceLineReviewIsCurrent() || _sourceLineReviewOwner is not { } owner ||
            CaptureFileReview() is not { } source || FileReviewComment.Create(source.RelativePath,
                source.Source, owner.Line, owner.Line, _sourceLineReviewText) is not { } comment)
            return false;

        var note = _sourceLineReviewText;
        if (!await source.Revalidate(_hostLifetime.Token) || !source.Current() ||
            !ReferenceEquals(owner, _sourceLineReviewOwner) || note != _sourceLineReviewText ||
            !TryBeginInspectorCopy()) return false;
        try { return await writeClipboard(comment.ToMarkdown()); }
        finally { CopyingInspectorContents = false; }
    }

    private int InspectorReviewLineCount() => InspectorSelectableSource is { } source
        ? PreviewTextDecoder.SplitSourceLines(source).Length : 0;

    private bool SourceLineReviewIsCurrent()
    {
        if (_sourceLineReviewOwner is not { } owner || !InspectorSourceViewportReady || IsInspectorTextEditing ||
            IsOrchestrationClosing || ComposerDraftVisit != owner.Visit ||
            _reviewSnapshot is not { } snapshot || snapshot.Version.Identity != owner.FileIdentity ||
            InspectorSelectableSource is not { } source || CaptureInspectorCopyScope() is not { } scope ||
            !ReferenceEquals(scope.Project, owner.Project) || !ReferenceEquals(scope.File, owner.File) ||
            scope.Context != owner.Context || !ProjectWorkspace.PathComparer.Equals(scope.Checkout, owner.Checkout))
            return false;
        var lines = PreviewTextDecoder.SplitSourceLines(source);
        return owner.Line <= lines.Length && lines[owner.Line - 1] == owner.LineText;
    }

    private void UpdateSourceLineReviewAfterLoad()
    {
        if (_sourceLineReviewOwner is not null && !SourceLineReviewIsCurrent())
            CancelSourceLineReview();
        else NotifySourceLineReview();
    }

    private void NotifySourceLineReview()
    {
        OnPropertyChanged(nameof(HasSourceLineReview));
        OnPropertyChanged(nameof(SourceLineReviewLine));
        OnPropertyChanged(nameof(SourceLineReviewText));
    }
}
