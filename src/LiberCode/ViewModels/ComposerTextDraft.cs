using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private DispatcherTimer? _composerTextDraftTimer;
    private (string ThreadId, string Text)? _pendingComposerTextDraft;
    private bool _restoringComposerTextDraft;

    partial void OnComposerTextChanged(string value)
    {
        if (_restoringComposerTextDraft || PersistentEngine is null || ActiveThread is not { } thread)
            return;

        // Capture the owning thread at edit time, not when the callback runs.
        _pendingComposerTextDraft = (thread.ThreadId, value);
        if (value.Length == 0)
        {
            // Manual clearing and submitting both clear the persisted copy now.
            FlushComposerTextDraft();
            return;
        }

        if (_composerTextDraftTimer is null)
        {
            _composerTextDraftTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _composerTextDraftTimer.Tick += (_, _) => FlushComposerTextDraft();
        }
        _composerTextDraftTimer.Stop();
        _composerTextDraftTimer.Start();
    }

    private void FlushComposerTextDraft()
    {
        _composerTextDraftTimer?.Stop();
        if (_pendingComposerTextDraft is not { } draft || PersistentEngine is not { } store)
            return;

        _pendingComposerTextDraft = null;
        try
        {
            store.WriteComposerDraft(draft.ThreadId, draft.Text);
        }
        catch (DbException exception)
        {
            // The live input remains available even if the local store is busy.
            Trace.TraceWarning("Could not save the local composer draft: {0}", exception.ErrorCode);
        }
    }

    private void RestoreComposerText(string? context)
    {
        _restoringComposerTextDraft = true;
        try
        {
            if (context is null)
            {
                ComposerText = "";
                return;
            }

            if (_drafts.TryGetValue(context, out var text))
            {
                ComposerText = text;
                return;
            }

            if (context == ActiveThread?.ThreadId && PersistentEngine is { } store)
            {
                try { text = store.ReadComposerDraft(context); }
                catch (DbException exception)
                {
                    Trace.TraceWarning("Could not read the local composer draft: {0}", exception.ErrorCode);
                }
            }
            ComposerText = text ?? "";
        }
        finally
        {
            _restoringComposerTextDraft = false;
        }
    }
}
