using System.Globalization;
using System.Text;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Native composer presentation for explicit attachments and validated local reply sources.</summary>
public static class ComposerContextPresentation
{
    public const int LabelMaxUtf16 = 200;
    public const string AttachmentOnlyBootstrapPrompt =
        "[User attached one or more files without additional text. Respond using the conversation context and the attached files.]";

    public static string SanitizeLabel(string label, string fallback)
    {
        if (label.Length == 0) return fallback;
        var cleaned = new StringBuilder(Math.Min(label.Length, LabelMaxUtf16 + 1));
        var inSpace = false;
        foreach (var character in label)
        {
            if (char.IsWhiteSpace(character) || character == '\ufeff' || char.IsControl(character) || character is '[' or ']' or '\\')
            {
                inSpace = cleaned.Length > 0;
                continue;
            }
            if (inSpace) cleaned.Append(' ');
            cleaned.Append(character);
            inSpace = false;
            // Look beyond the boundary so the grapheme segmenter can see
            // whether the next cluster straddles the display limit.
            if (cleaned.Length > LabelMaxUtf16 + 32) break;
        }
        var bounded = GraphemePrefix(cleaned.ToString(), LabelMaxUtf16).TrimEnd();
        return bounded.Length == 0 ? fallback : bounded;
    }

    public static string GraphemePrefix(string text, int maxUtf16)
    {
        if (maxUtf16 <= 0) return "";
        if (text.Length <= maxUtf16) return text;
        var end = 0;
        while (end < maxUtf16)
        {
            var length = StringInfo.GetNextTextElementLength(text.AsSpan(end));
            if (length > maxUtf16 - end) break;
            end += length;
        }
        return text[..end];
    }

    // Caller supplies only actual selected, persisted/snapshot-verified attachments.
    // A marker, URL or draft's plain text never proves any attachment exists.
    public static string RestoreAttachmentOnlyBootstrap(string providerInput, IReadOnlyList<MessageAttachment> preparedAttachments)
    {
        if (preparedAttachments.Count == 0) return providerInput;
        var text = providerInput.AsSpan().Trim();
        if (text.IsEmpty) return AttachmentOnlyBootstrapPrompt;
        return text.Equals("Ultrathink:", StringComparison.OrdinalIgnoreCase)
            ? "Ultrathink:\n" + AttachmentOnlyBootstrapPrompt : providerInput;
    }

    // Old native drafts stored only the turn ID; later native tool references
    // use a reserved key in that same column. Never infer either from the body.
    public static (ChatTurnRecord Turn, string? ActivityId)? FindStoredLocalReplySource(ThreadRecord owner, string? key)
    {
        if (!ToolStepCitation.TryGetStorageSource(key, out var turnId, out var activityId)) return null;
        var reference = new TurnReplyReference(owner.ThreadId, turnId, "", activityId);
        return FindLocalReplySource(owner, owner.ThreadId, reference) is { } turn ? (turn, activityId) : null;
    }

    public static ChatTurnRecord? FindLocalReplySource(ThreadRecord? owner, string? routeThreadId, TurnReplyReference reference)
    {
        if (owner is null || owner.ThreadId != routeThreadId || owner.ThreadId != reference.ThreadId)
            return null;
        ChatTurnRecord? result = null;
        foreach (var turn in owner.Turns)
        {
            if (turn.TurnId != reference.TurnId) continue;
            if (result is not null) return null;
            result = turn;
        }
        return result;
    }
}
