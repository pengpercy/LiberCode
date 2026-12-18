using System.Data.Common;
using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed class SentReviewChip
{
    internal SentReviewChip(string owner, string turnId, SentReviewComment comment)
    {
        Owner = owner;
        TurnId = turnId;
        Comment = comment;
        Label = comment.Path + RangeLabel(comment.Header);
    }

    internal string Owner { get; }
    internal string TurnId { get; }
    internal SentReviewComment Comment { get; }
    public string Label { get; }
    public string Description => (UiText.IsEnglish ? "Review comment, " : "审查备注，") + Label;

    internal const string SourceRangePrefix = "file-lines ";

    internal static (int First, int Last)? SourceRange(string header)
    {
        if (!header.StartsWith(SourceRangePrefix, StringComparison.Ordinal)) return null;
        var range = header.AsSpan(SourceRangePrefix.Length);
        if (range.Length < 2 || range[0] != 'L') return null;
        var cut = range.IndexOf(" to L", StringComparison.Ordinal);
        if (!int.TryParse(cut < 0 ? range[1..] : range[1..cut], NumberStyles.None, CultureInfo.InvariantCulture, out var first) ||
            first <= 0) return null;
        var last = first;
        if (cut >= 0 && (!int.TryParse(range[(cut + 5)..], NumberStyles.None, CultureInfo.InvariantCulture, out last) ||
            last < first || last - first >= 200)) return null;
        return (first, last);
    }

    private static string RangeLabel(string header)
    {
        if (SourceRange(header) is { } sourceRange)
            return sourceRange.First == sourceRange.Last ? FormattableString.Invariant($":L{sourceRange.First}") :
                FormattableString.Invariant($":L{sourceRange.First}–L{sourceRange.Last}");
        // The existing hunk owns the post-image range. Never infer one from note
        // text, a pasted location marker, a filename or the number of diff rows.
        var plus = header.IndexOf(" +", StringComparison.Ordinal);
        if (!header.StartsWith("@@ -", StringComparison.Ordinal) || plus <= 0) return "";
        var start = plus + 2;
        var end = header.IndexOf(" @@", start, StringComparison.Ordinal);
        if (end <= start) return "";
        var range = header.AsSpan(start, end - start);
        var comma = range.IndexOf(',');
        var length = 1;
        if (!int.TryParse(comma < 0 ? range : range[..comma], NumberStyles.None, CultureInfo.InvariantCulture, out var first) ||
            first <= 0 || (comma >= 0 && !int.TryParse(range[(comma + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out length)) ||
            length < 1 || length - 1 > int.MaxValue - first) return "";
        return length == 1 ? FormattableString.Invariant($":L{first}") :
            FormattableString.Invariant($":L{first}–L{first + (length - 1)}");
    }
}

public sealed partial class ChatTurnViewModel
{
    private IReadOnlyList<SentReviewChip> _sentReviews = [];
    public IReadOnlyList<SentReviewChip> SentReviews
    {
        get => _sentReviews;
        internal set
        {
            if (SetProperty(ref _sentReviews, value)) OnPropertyChanged(nameof(HasSentReviews));
        }
    }
    public bool HasSentReviews => SentReviews.Count != 0;
}

public sealed partial class MainWindowViewModel
{
    private void LoadSentReviews(string? owner, ChatTurnRecord turn, ChatTurnViewModel model)
    {
        model.SentReviews = [];
        // A cheap negative filter avoids opening a connection for every ordinary
        // message. Even a byte-for-byte copy cannot grant review provenance.
        if (owner is null || turn.IsInherited || turn.UserMessage is not { Length: > 0 } message ||
            !message.Contains(ReviewQuoteOpening, StringComparison.Ordinal) ||
            PersistentEngine is not { } store) return;
        try
        {
            model.SentReviews = store.ReadSentReviewComments(owner, turn)
                .Select(note => new SentReviewChip(owner, turn.TurnId, note)).ToArray();
        }
        catch (DbException) { /* The original plain transcript is still readable. */ }
    }

    internal bool OwnsSentReview(SentReviewChip chip)
    {
        if (ActiveThread?.ThreadId != chip.Owner || PersistentEngine is not { } store ||
            ActiveTurns.FirstOrDefault(row => row.Record.TurnId == chip.TurnId && row.SentReviews.Contains(chip)) is not { } model)
            return false;
        try { return store.ReadSentReviewComments(chip.Owner, model.Record).Contains(chip.Comment); }
        catch (DbException) { return false; }
    }
}
