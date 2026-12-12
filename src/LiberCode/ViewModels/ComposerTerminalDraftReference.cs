using System.Data.Common;
using System.Text.RegularExpressions;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool InsertCapturedTerminalDraftReference(TerminalTab terminal, int selectionStart, int selectionEnd,
        (int LineStart, int LineEnd, string Text) captured, out int caret)
    {
        caret = 0;
        if (PersistentEngine is not { } store || ActiveThread is not { } thread ||
            CurrentProject is not { IsRemote: false, IsArchived: false } ||
            _archivedThreads.Contains(thread.ThreadId) || !Terminals.Contains(terminal) ||
            terminal.RemoteHost is not null || !CanShowActionTerminal(terminal)) return false;

        var original = ComposerText;
        if (selectionStart < 0 || selectionEnd < selectionStart || selectionEnd > original.Length) return false;
        if (string.IsNullOrWhiteSpace(captured.Text) || captured.Text.Length > 16_384) return false;

        var id = Guid.NewGuid().ToString("N");
        var name = ComposerContextPresentation.SanitizeLabel(terminal.Title, "Terminal");
        var marker = $"[{name}](t3-context://v1/terminal/{id})";
        // Match inline context editing: keep existing boundaries, supply the
        // missing one and reuse exactly one following plain space if present.
        var leading = selectionStart > 0 && original[selectionStart - 1] is not (' ' or '\r' or '\n' or '\t') ? " " : "";
        var tail = selectionEnd < original.Length && original[selectionEnd] == ' ' ? selectionEnd + 1 : selectionEnd;
        var replacement = leading + marker + " ";
        var body = string.Concat(original.AsSpan(0, selectionStart), replacement, original.AsSpan(tail));
        try
        {
            var pendingHere = _pendingComposerTextDraft is { IsProject: false } pending && pending.Id == thread.ThreadId;
            var guard = pendingHere ? _pendingComposerDraftGuard : store.ReadComposerDraftWriteGuard(thread.ThreadId);
            if (guard is null || (!pendingHere && (guard.Body ?? "") != original)) return false;
            var reply = ReplyDraft is { } currentReply && currentReply.ThreadId == thread.ThreadId
                ? ToolStepCitation.StorageKey(currentReply) : null;
            if (!store.TryInsertTerminalDraftReference(thread.ThreadId, guard, body,
                new(id, marker, captured.LineStart, captured.LineEnd, captured.Text), reply, CachedDraftAttachments())) return false;
            ClearPendingStashEdit(thread.ThreadId);
            _composerTextDraftRetries.Remove(thread.ThreadId);
            SetComposerDraftFields(body, ReplyDraft, persist: false);
            caret = selectionStart + replacement.Length;
            return true;
        }
        catch (DbException) { return false; }
    }

    private bool ValidateExpandedTerminalDraftSubmission(string original, ComposerSubmission submission)
    {
        if (original == submission.Text || ComposerSubmissionValidator.ValidateProviderTurn(submission.Text, submission.ReplyTo).CanDispatch)
            return true;
        AttachmentFeedback = UiText.T("引用的终端输出使提示词超出长度限制。请缩短引用；草稿未发送。");
        return false;
    }

    private string ResolveTerminalDraftReferences(string prompt)
    {
        if (!prompt.Contains("t3-context://v1/terminal/", StringComparison.Ordinal) ||
            ActiveThread is not { } thread || PersistentEngine is not { } store) return prompt;
        try
        {
            // Only the active thread's saved draft can resolve a marker; a
            // pasted token alone never reads another thread or the live screen.
            var scoped = store.ReadTerminalDraftReferences(thread.ThreadId).ToDictionary(item => item.Marker, StringComparer.Ordinal);
            if (scoped.Count == 0) return prompt;
            return Regex.Replace(prompt, @"\[[^\[\]\r\n]*\]\(t3-context://v1/terminal/[a-f0-9]{32}\)", match =>
            {
                if (!scoped.TryGetValue(match.Value, out var item)) return match.Value;
                var quote = "> " + item.Text.Replace("\n", "\n> ", StringComparison.Ordinal);
                var lines = FormattableString.Invariant($"[{item.LineStart}–{item.LineEnd}]");
                var labelEnd = item.Marker.IndexOf("](", StringComparison.Ordinal) + 1;
                return $"\n\n{item.Marker[..labelEnd]} {lines}\n{quote}\n\n";
            }, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }
        catch (Exception error) when (error is DbException or RegexMatchTimeoutException) { }
        return prompt;
    }
}
