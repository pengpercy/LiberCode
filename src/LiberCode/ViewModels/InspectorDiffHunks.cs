using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class DiffHunkRow(GitStageHunk hunk) : ObservableObject
{
    internal int Id => hunk.Id;
    public string Header => hunk.Header;
    public string Text => hunk.Text;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isReviewOpen;

    [ObservableProperty]
    private string _note = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStoredReview), nameof(SaveReviewLabel))]
    private ComposerReviewDraftReference? _storedReview;

    public bool HasStoredReview => StoredReview is not null;
    public string SaveReviewLabel => UiText.T(HasStoredReview ? "保存草稿备注" : "添加到对话草稿");
}

public sealed record DiffHunkPanel(string Path, IReadOnlyList<DiffHunkRow> Rows);

public sealed partial class MainWindowViewModel
{
    private readonly GitSelectiveStage _selectiveStage = new();
    private GitSelectiveStageOffer? _diffHunkOffer;
    private CancellationTokenSource? _diffHunkLifetime;
    private int _diffRowsRequest = -1;

    [ObservableProperty]
    private DiffHunkPanel? _inspectorHunks;

    partial void OnInspectorHunksChanged(DiffHunkPanel? value) => UpdateDiffTestFileVisibility();

    [ObservableProperty]
    private bool _isDiffHunkBusy;

    [ObservableProperty]
    private string _diffHunkFeedback = "";

    [RelayCommand]
    private void CloseDiffHunkPanel() => ResetDiffHunkPanel();

    private void ResetDiffHunkPanel(bool keepFeedback = false)
    {
        if (_diffHunkLifetime is { } lifetime)
        {
            _diffHunkLifetime = null;
            lifetime.Cancel();
            lifetime.Dispose();
        }

        _diffHunkOffer = null;
        InspectorHunks = null;
        IsDiffHunkBusy = false;
        if (!keepFeedback) DiffHunkFeedback = "";
    }

    [RelayCommand]
    private async Task OpenDiffHunks(DiffFileGroupViewModel? group)
    {
        if (group is null || !group.OffersUnstagedHunks || !InspectorDiffFiles.Contains(group) || !DiffEntryStillCurrent())
            return;

        ResetDiffHunkPanel();
        var owner = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _diffHunkLifetime = owner;
        var root = InspectorWorkingDirectory;
        var request = _workspaceRequest;
        IsDiffHunkBusy = true;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var offer = await Task.Run(() => _selectiveStage.InspectAsync(root, group.RelativePath, deadline.Token), deadline.Token);
            if (!OwnsDiffHunks(owner, root, request)) return;
            if (offer is null || offer.Hunks.Count == 0)
            {
                DiffHunkFeedback = UiText.T("没有可选择的未暂存片段。");
                return;
            }

            _diffHunkOffer = offer;
            var panel = new DiffHunkPanel(offer.RelativePath, offer.Hunks.Select(hunk => new DiffHunkRow(hunk)).ToArray());
            RefreshScopedReviewNotes(offer, panel);
            InspectorHunks = panel;
        }
        catch (OperationCanceledException)
        {
            if (OwnsDiffHunks(owner, root, request))
                DiffHunkFeedback = UiText.T("未能读取未暂存片段。");
        }
        finally
        {
            if (ReferenceEquals(_diffHunkLifetime, owner)) IsDiffHunkBusy = false;
        }
    }

    [RelayCommand]
    private async Task StageSelectedDiffHunks()
    {
        if (IsDiffHunkBusy || _diffHunkLifetime is not { } owner || _diffHunkOffer is not { } offer ||
            InspectorHunks is not { } panel || !DiffEntryStillCurrent()) return;
        if (panel.Rows.Any(row => !string.IsNullOrWhiteSpace(row.Note)))
        {
            DiffHunkFeedback = UiText.T("请先将审查备注加入草稿，或清空备注。");
            return;
        }
        var selected = panel.Rows.Where(row => row.IsSelected).Select(row => row.Id).ToArray();
        if (selected.Length == 0)
        {
            DiffHunkFeedback = UiText.T("请选择要暂存的片段。");
            return;
        }

        var request = _workspaceRequest;
        if (!OwnsDiffHunks(owner, offer.Checkout, request)) return;
        IsDiffHunkBusy = true;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var result = await Task.Run(() => _selectiveStage.StageHunksAsync(offer, selected, deadline.Token), deadline.Token);
            if (!OwnsDiffHunks(owner, offer.Checkout, request)) return;
            DiffHunkFeedback = UiText.T(result switch
            {
                GitSelectiveStageResult.Staged => "所选片段已暂存。其他改动保持不变。",
                GitSelectiveStageResult.StaleOrUnsupported => "改动已变化，请重新打开片段。",
                GitSelectiveStageResult.IndexBusy => "Git 索引忙，请稍后重试。",
                _ => "未能暂存片段。"
            });
            if (result == GitSelectiveStageResult.Staged)
            {
                ResetDiffHunkPanel(keepFeedback: true);
                var refresh = ++_workspaceRequest;
                QueueStructuredDiff(offer.Checkout, refresh);
            }
            else if (result == GitSelectiveStageResult.StaleOrUnsupported) ResetDiffHunkPanel(keepFeedback: true);
        }
        catch (OperationCanceledException)
        {
            if (OwnsDiffHunks(owner, offer.Checkout, request))
                DiffHunkFeedback = UiText.T("未能暂存片段。");
        }
        finally
        {
            if (ReferenceEquals(_diffHunkLifetime, owner)) IsDiffHunkBusy = false;
        }
    }

    [RelayCommand]
    private async Task AddDiffHunkReview(DiffHunkRow? row)
    {
        if (row is null || IsDiffHunkBusy || _diffHunkLifetime is not { } owner || _diffHunkOffer is not { } offer ||
            InspectorHunks?.Rows.Contains(row) != true || ActiveThread is not { } thread || _archivedThreads.Contains(thread.ThreadId))
            return;
        if (string.IsNullOrWhiteSpace(row.Note)) return;

        var note = row.Note;
        var request = _workspaceRequest;
        var composer = ComposerContextId;
        var visit = _composerDraftVisit;
        if (!OwnsDiffHunks(owner, offer.Checkout, request)) return;
        IsDiffHunkBusy = true;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var stillCurrent = await Task.Run(() => _selectiveStage.IsCurrentAsync(offer, deadline.Token), deadline.Token);
            if (!OwnsDiffHunks(owner, offer.Checkout, request) || ActiveThread?.ThreadId != thread.ThreadId ||
                ComposerContextId != composer || _composerDraftVisit != visit || row.Note != note || _archivedThreads.Contains(thread.ThreadId))
                return;
            if (!stillCurrent)
            {
                DiffHunkFeedback = UiText.T("改动已变化，请重新打开片段。");
                // Preserve typed review text when the patch is stale.
                return;
            }

            if (PersistentEngine is { } store)
            {
                if (!TrySaveNoteOnCurrentDraft(store, thread, offer, row, note))
                {
                    ReviewEditNotSaved();
                    return;
                }
            }
            else
            {
                var heading = UiText.T("本地差异审查");
                var addition = $"{heading}: {offer.RelativePath}\n{row.Header}\n{note.Trim()}";
                ComposerText = string.IsNullOrWhiteSpace(ComposerText) ? addition : $"{ComposerText}\n\n{addition}";
            }
            row.Note = "";
            row.IsReviewOpen = false;
            DiffHunkFeedback = UiText.T("已添加到主对话输入框。");
        }
        catch (OperationCanceledException)
        {
            if (OwnsDiffHunks(owner, offer.Checkout, request))
                DiffHunkFeedback = UiText.T("未能读取未暂存片段。");
        }
        finally
        {
            if (ReferenceEquals(_diffHunkLifetime, owner)) IsDiffHunkBusy = false;
        }
    }

    private bool DiffEntryStillCurrent() => !IsStaticPreview && CurrentProject is { IsRemote: false, IsArchived: false } &&
        IsRightPanelOpen && ShowsWorkspaceDiff &&
        _diffRowsRequest == _workspaceRequest;

    private bool OwnsDiffHunks(CancellationTokenSource owner, string root, int request) => DiffEntryStillCurrent() &&
        ReferenceEquals(owner, _diffHunkLifetime) && !owner.IsCancellationRequested && request == _workspaceRequest &&
        InspectorWorkingDirectory == root;
}
