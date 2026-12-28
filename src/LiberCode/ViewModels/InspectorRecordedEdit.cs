using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

// This surface never creates GitFileDiffEntry objects. It cannot stage a recorded
// patch, load repository context for it, or modify the Git accordion defaults.
public sealed partial class RecordedEditReview : ObservableObject
{
    internal RecordedEditReview(ChatTurnViewModel turn, TurnActivityViewModel row, RecordedEditSource source,
        string threadId, string projectId, long visit, LiveRecordedEditTarget? completionTarget = null)
    {
        CompletionTarget = completionTarget;
        Turn = turn;
        Row = row;
        Source = source;
        ThreadId = threadId;
        ProjectId = projectId;
        Visit = visit;
        Revision = row.Revision;
        Reference = source.Match(turn.Record.ReferencedFiles);
        Lines = UnifiedDiffParser.Parse(row.RecordedEditPatch!).Select(line =>
            new DiffLine(line.LineNumber, line.Prefix, line.Content)
                { MissingNewline = line.MissingNewline }).ToArray();
    }

    internal ChatTurnViewModel Turn { get; }
    internal TurnActivityViewModel Row { get; }
    internal RecordedEditSource Source { get; }
    internal string ThreadId { get; }
    internal string ProjectId { get; }
    internal long Visit { get; }
    internal int Revision { get; }
    internal LiveRecordedEditTarget? CompletionTarget { get; }
    internal InlineFileReference? Reference { get; }
    public string Label => Source.Label;
    public string Caption => Row.RecordedEditLabel;
    public bool HasReference => Reference is not null;
    public IReadOnlyList<DiffLine> Lines { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Disclosure))]
    private bool _isExpanded = true;

    public string Disclosure => string.Format(CultureInfo.CurrentCulture, UiText.T(IsExpanded ? "收起 {0}" : "展开 {0}"), Label);

    [ObservableProperty] private string _feedback = "";
}

public sealed partial class MainWindowViewModel
{
    private RecordedEditReview? _recordedReview;
    public RecordedEditReview? RecordedReview => _recordedReview;
    public bool ShowsWorkspaceDiff => IsDiffTab && RecordedReview is null && PendingRecordedReview is null;

    private bool OwnsRecordedEdit(RecordedEditReview review) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing && !_hostLifetime.IsCancellationRequested &&
        ActiveThread is { ImportedConversation: null } thread && thread.ThreadId == review.ThreadId &&
        thread.ProjectId == review.ProjectId && !_archivedThreads.Contains(thread.ThreadId) &&
        _delegations.FindByChild(thread.ThreadId) is null &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == review.ProjectId &&
        InspectorWorkingDirectory == review.Source.Root && ComposerDraftVisit == review.Visit &&
        !review.Turn.IsReadOnlyConversation && !review.Turn.Record.IsInherited && ActiveTurns.Contains(review.Turn) &&
        review.Row.Revision == review.Revision && ReferenceEquals(review.Row.RecordedSource, review.Source) &&
        review.Row.Item is { Lifecycle: TurnActivityLifecycle.Completed, Id.Length: > 0 } item &&
        review.Turn.VisibleActivities.Contains(review.Row) && review.Turn.VisibleActivities.Count(r => r.Item.Id == item.Id) == 1 &&
        ReferenceEquals(review.Reference, review.Source.Match(review.Turn.Record.ReferencedFiles));

    internal async Task ReviewRecordedEditAsync(ChatTurnViewModel turn, TurnActivityViewModel row, Func<bool> mounted)
    {
        if (!mounted() || !row.ShowActivityDetails || IsDiffHunkBusy || ActiveThread is not { } thread ||
            row.RecordedSource is not { } source || !row.HasRecordedEdit) return;
        var review = new RecordedEditReview(turn, row, source, thread.ThreadId, thread.ProjectId, ComposerDraftVisit);
        if (review.Lines.Count == 0 || !OwnsRecordedEdit(review)) return;
        var next = _inspectorOpenFileRequest + 1;
        await SelectInspectorTabFromUserAsync("Diff");
        if (!mounted() || !row.ShowActivityDetails || _inspectorOpenFileRequest != next || !IsRightPanelOpen ||
            !IsDiffTab || IsDiffHunkBusy || !OwnsRecordedEdit(review)) return;
        CancelDeferredDiffReveal();
        SetRecordedReview(review);
    }

    private void SetRecordedReview(RecordedEditReview? review)
    {
        SetPendingRecordedReview(null);
        if (ReferenceEquals(_recordedReview, review)) return;
        if (_recordedReview is { } previous)
        {
            previous.Row.PropertyChanged -= RecordedEditChanged;
            previous.Turn.PropertyChanged -= RecordedEditChanged;
            ActiveTurns.CollectionChanged -= RecordedTurnChanged;
        }
        _recordedReview = review;
        if (review is not null)
        {
            review.Row.PropertyChanged += RecordedEditChanged;
            review.Turn.PropertyChanged += RecordedEditChanged;
            ActiveTurns.CollectionChanged += RecordedTurnChanged;
        }
        OnPropertyChanged(nameof(RecordedReview));
        if (review is not null) CloseCommittedBranchChanges();
        OnPropertyChanged(nameof(ShowsWorkspaceDiff));
    }

    private void RecordedEditChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TurnActivityViewModel.CanReviewRecordedEdit) or nameof(ChatTurnViewModel.Record)
            or nameof(ChatTurnViewModel.PresentedWorkRows) or nameof(TurnActivityViewModel.File))
            RevalidateRecordedEdit();
    }

    private void RecordedTurnChanged(object? sender, NotifyCollectionChangedEventArgs e) => RevalidateRecordedEdit();

    private void RevalidateRecordedEdit()
    {
        if (PendingRecordedReview is { } pending && (!IsRightPanelOpen || !IsDiffTab || !OwnsPendingRecordedScope(pending)))
            SetPendingRecordedReview(null);
        if (RecordedReview is { } review && (!IsRightPanelOpen || !IsDiffTab || !OwnsRecordedEdit(review)))
            SetRecordedReview(null);
    }

    internal void ReturnToGitDiff(RecordedEditReview review)
    {
        if (ReferenceEquals(RecordedReview, review)) SetRecordedReview(null);
    }

    internal async Task OpenRecordedEditSourceAsync(RecordedEditReview review, Func<bool> mounted)
    {
        bool Current() => ReferenceEquals(RecordedReview, review) && IsDiffTab && IsRightPanelOpen &&
            mounted() && OwnsRecordedEdit(review);
        if (!Current() || review.Reference is not { } file) return;
        var navigation = ++_inspectorOpenFileRequest;
        var root = review.Source.Root;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var verified = await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(file.FullPath, root, [root], timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            if (navigation != _inspectorOpenFileRequest || !Current()) return;
            if (verified is not null)
            {
                await OpenFileInRightPanelCoreAsync(file, Current);
                return;
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception) { }
        if (navigation == _inspectorOpenFileRequest && Current())
            review.Feedback = UiText.T("无法读取当前项目文件");
    }
}
