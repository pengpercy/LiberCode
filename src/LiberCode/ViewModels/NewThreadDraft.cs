using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private DispatcherTimer? _newThreadDraftTimer;
    private (string ProjectId, string Body, string? PreviousRevision)? _pendingNewThreadDraft;
    private string? _shownNewThreadDraftRevision;
    private bool _restoringNewThreadDraft;

    partial void OnNewThreadPromptChanged(string value)
    {
        if (_restoringNewThreadDraft || !IsNewThreadOpen || NewThreadProject is not { IsArchived: false } project ||
            PersistentEngine is null) return;

        _pendingNewThreadDraft = (project.Id, value, _shownNewThreadDraftRevision);
        if (value.Length == 0)
        {
            FlushNewThreadDraft();
            return;
        }

        if (_newThreadDraftTimer is null)
        {
            _newThreadDraftTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _newThreadDraftTimer.Tick += (_, _) => FlushNewThreadDraft();
        }
        _newThreadDraftTimer.Stop();
        _newThreadDraftTimer.Start();
    }

    private void FlushNewThreadDraft()
    {
        _newThreadDraftTimer?.Stop();
        if (_pendingNewThreadDraft is not { } draft || PersistentEngine is not { } store) return;

        _pendingNewThreadDraft = null;
        try
        {
            var revision = store.WriteNewThreadDraft(draft.ProjectId, draft.Body, draft.PreviousRevision);
            if (NewThreadProject?.Id == draft.ProjectId) _shownNewThreadDraftRevision = revision;
        }
        catch (DbException ex)
        {
            Trace.TraceWarning("Could not save the local new conversation draft: {0}", ex.ErrorCode);
        }
    }

    private void RestoreNewThreadDraft(ProjectOption? project)
    {
        FlushNewThreadDraft();
        _restoringNewThreadDraft = true;
        try
        {
            var draft = project is { IsArchived: false } ? PersistentEngine?.ReadNewThreadDraft(project.Id) : null;
            _shownNewThreadDraftRevision = draft?.Revision;
            NewThreadPrompt = draft?.Body ?? "";
        }
        catch (DbException ex)
        {
            _shownNewThreadDraftRevision = null;
            NewThreadPrompt = "";
            Trace.TraceWarning("Could not read the local new conversation draft: {0}", ex.ErrorCode);
        }
        finally { _restoringNewThreadDraft = false; }
    }

    private bool MoveNewThreadDraft(string projectId, string threadId, string body, string? revision)
    {
        try
        {
            return PersistentEngine?.TransferNewThreadDraft(projectId, threadId, body, revision) == false;
        }
        catch (DbException ex)
        {
            Trace.TraceWarning("Could not transfer the local new conversation draft: {0}", ex.ErrorCode);
            return true;
        }
    }
}
