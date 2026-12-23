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
    private const int MaximumRememberedHunkNotes = 16;
    private const int MaximumRememberedHunkNoteLength = 4000;
    private sealed record HiddenDiffHunkNote(int Id, string Text);
    private sealed record HiddenDiffHunkNotes(DiffDisclosureScope Scope, string Project, string Thread, long Visit,
        string? BaselineObject, GitSelectiveStageOffer Receipt, HiddenDiffHunkNote[] Notes);
    private sealed class HiddenDiffHunkReveal(long generation, HiddenDiffHunkNotes notes)
    {
        public long Generation { get; } = generation;
        public HiddenDiffHunkNotes Notes { get; } = notes;
        public bool Started { get; set; }
    }
    private HiddenDiffHunkNotes? _hiddenDiffHunkNotes;
    private HiddenDiffHunkReveal? _hiddenDiffHunkReveal;
    private long _hiddenDiffHunkGeneration;
    private DiffFileGroupViewModel? _diffHunkFile;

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
    private void CloseDiffHunkPanel()
    {
        RetireHiddenDiffHunkReveal(discardNotes: true);
        ResetDiffHunkPanel();
    }

    private void UpdateHiddenDiffHunkVisibility(bool visible)
    {
        RetireHiddenDiffHunkReveal(discardNotes: false);
        if (!visible)
        {
            RememberHiddenDiffHunkNotes();
            return;
        }

        if (_hiddenDiffHunkNotes is not { } hidden) return;
        if (OwnsHiddenDiffHunkNotes(hidden))
            _hiddenDiffHunkReveal = new(_hiddenDiffHunkGeneration, hidden);
        else
            _hiddenDiffHunkNotes = null;
    }

    private void RetireHiddenDiffHunkReveal(bool discardNotes)
    {
        _hiddenDiffHunkGeneration++;
        _hiddenDiffHunkReveal = null;
        if (discardNotes) _hiddenDiffHunkNotes = null;
    }

    // The visibility notification runs before ToggleRightPanelCore retires the active offer.
    // Hold only detached text and a sealed matching receipt; never retain a live editor or request.
    private void RememberHiddenDiffHunkNotes()
    {
        if (IsDiffHunkBusy || !IsDiffTab || !ShowsWorkspaceDiff || IsStaticPreview || IsImportedPreview ||
            IsOrchestrationClosing || !CanWriteMainConversation || CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            ActiveThread is not { ImportedConversation: null } thread || !IsAvailableLocalThread(thread) ||
            !CanOwnDraftReview(thread) ||
            _diffRowsRequest != _workspaceRequest || _diffProjectionScope is not { } scope ||
            scope.Conversation != ComposerContextId || scope.Directory != InspectorWorkingDirectory ||
            _diffHunkOffer is not { } receipt || _diffHunkFile is not { } file ||
            !InspectorDiffFiles.Contains(file) || InspectorHunks is not { } panel) return;
        var notes = panel.Rows.Where(row => row.IsReviewOpen && !row.HasStoredReview && !string.IsNullOrWhiteSpace(row.Note))
            .Take(MaximumRememberedHunkNotes + 1).Select(row => new HiddenDiffHunkNote(row.Id, row.Note)).ToArray();
        _hiddenDiffHunkNotes = notes.Length is > 0 and <= MaximumRememberedHunkNotes &&
            notes.All(note => note.Text.Length <= MaximumRememberedHunkNoteLength)
            ? new(scope, project.Id, thread.ThreadId, ComposerDraftVisit, file.BaselineObject, receipt, notes)
            : null;
    }

    private bool OwnsHiddenDiffHunkNotes(HiddenDiffHunkNotes hidden) =>
        IsDiffTab && ShowsWorkspaceDiff && !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CanWriteMainConversation && CurrentProject is { IsRemote: false, IsArchived: false } project &&
        project.Id == hidden.Project && ActiveThread is { ImportedConversation: null } thread &&
        thread.ThreadId == hidden.Thread && IsAvailableLocalThread(thread) && CanOwnDraftReview(thread) &&
        ComposerDraftVisit == hidden.Visit && ComposerContextId == hidden.Scope.Conversation &&
        InspectorWorkingDirectory == hidden.Scope.Directory;

    private void RetireHiddenDiffHunkNotesOutsideOwner()
    {
        if (_hiddenDiffHunkNotes is { } hidden && !OwnsHiddenDiffHunkNotes(hidden))
            RetireHiddenDiffHunkReveal(discardNotes: true);
    }

    private void RestoreNotesFromCompletedDiffFrame(int request)
    {
        if (_hiddenDiffHunkReveal is not { Started: false } reveal || request != _workspaceRequest ||
            !IsRightPanelOpen || !DiffEntryStillCurrent() || IsDiffLoading || IsDiffHunkBusy || InspectorHunks is not null) return;
        var matches = InspectorDiffFiles.Where(file => file.OffersUnstagedHunks &&
            string.Equals(file.RelativePath, reveal.Notes.Receipt.RelativePath, StringComparison.Ordinal)).Take(2).ToArray();
        if (matches is not [var group] || !OwnsHiddenDiffHunkReveal(reveal, group, request))
        {
            RetireHiddenDiffHunkReveal(discardNotes: true);
            return;
        }

        reveal.Started = true;
        _ = OpenDiffHunksCoreAsync(group, reveal);
    }

    private bool OwnsHiddenDiffHunkReveal(HiddenDiffHunkReveal reveal, DiffFileGroupViewModel group, int request) =>
        ReferenceEquals(_hiddenDiffHunkReveal, reveal) && reveal.Generation == _hiddenDiffHunkGeneration &&
        ReferenceEquals(_hiddenDiffHunkNotes, reveal.Notes) && OwnsHiddenDiffHunkNotes(reveal.Notes) &&
        _diffProjectionScope == reveal.Notes.Scope && group.BaselineObject == reveal.Notes.BaselineObject &&
        InspectorDiffFiles.Contains(group) && request == _workspaceRequest && DiffEntryStillCurrent() && !IsDiffLoading;

    private static bool TryRestoreHiddenHunkNoteRows(HiddenDiffHunkNotes hidden, DiffHunkPanel panel)
    {
        var restored = false;
        foreach (var note in hidden.Notes)
        {
            var target = panel.Rows.SingleOrDefault(row => row.Id == note.Id);
            if (target is not { HasStoredReview: false }) continue;
            target.Note = note.Text;
            target.IsReviewOpen = true;
            restored = true;
        }
        return restored;
    }

    private void ResetDiffHunkPanel(bool keepFeedback = false)
    {
        if (_diffHunkLifetime is { } lifetime)
        {
            _diffHunkLifetime = null;
            lifetime.Cancel();
            lifetime.Dispose();
        }

        _diffHunkOffer = null;
        _diffHunkFile = null;
        InspectorHunks = null;
        IsDiffHunkBusy = false;
        if (!keepFeedback) DiffHunkFeedback = "";
    }

    [RelayCommand]
    private Task OpenDiffHunks(DiffFileGroupViewModel? group)
    {
        if (group is null || !group.OffersUnstagedHunks || !InspectorDiffFiles.Contains(group) || !DiffEntryStillCurrent())
            return Task.CompletedTask;
        RetireHiddenDiffHunkReveal(discardNotes: true);
        return OpenDiffHunksCoreAsync(group);
    }

    private async Task OpenDiffHunksCoreAsync(DiffFileGroupViewModel group, HiddenDiffHunkReveal? reveal = null)
    {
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
            if (!OwnsDiffHunks(owner, root, request) ||
                (reveal is not null && !OwnsHiddenDiffHunkReveal(reveal, group, request))) return;
            var offer = await Task.Run(() => _selectiveStage.InspectAsync(root, group.RelativePath, deadline.Token), deadline.Token);
            if (!OwnsDiffHunks(owner, root, request)) return;
            if (offer is null || offer.Hunks.Count == 0)
            {
                if (reveal is null) DiffHunkFeedback = UiText.T("没有可选择的未暂存片段。");
                return;
            }
            if (reveal is not null && (!OwnsHiddenDiffHunkReveal(reveal, group, request) ||
                !GitSelectiveStage.IsSameInspectedDiff(reveal.Notes.Receipt, offer))) return;

            var panel = new DiffHunkPanel(offer.RelativePath, offer.Hunks.Select(hunk => new DiffHunkRow(hunk)).ToArray());
            RefreshScopedReviewNotes(offer, panel);
            if (reveal is not null && (!TryRestoreHiddenHunkNoteRows(reveal.Notes, panel) ||
                !OwnsDiffHunks(owner, root, request) || !OwnsHiddenDiffHunkReveal(reveal, group, request))) return;
            _diffHunkOffer = offer;
            _diffHunkFile = group;
            InspectorHunks = panel;
        }
        catch (OperationCanceledException)
        {
            if (reveal is null && OwnsDiffHunks(owner, root, request))
                DiffHunkFeedback = UiText.T("未能读取未暂存片段。");
        }
        finally
        {
            if (reveal is not null && ReferenceEquals(reveal, _hiddenDiffHunkReveal))
                RetireHiddenDiffHunkReveal(discardNotes: true);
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
                QueueDetailsLinkedPullRequestRefresh();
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
