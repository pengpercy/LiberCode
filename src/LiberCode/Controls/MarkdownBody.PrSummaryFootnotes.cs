using Avalonia.VisualTree;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    // Only RightPanelTabs' one named, complete PR Summary can grant this
    // presentation-only scope. A loose model binding is not sufficient.
    private Func<bool>? _prSummaryFootnoteOwner;
    private Func<bool>? _renderedPrSummaryFootnoteOwner;

    internal void SetPrSummaryFootnoteOwner(Func<bool>? owner)
    {
        if (ReferenceEquals(_prSummaryFootnoteOwner, owner) &&
            ReferenceEquals(_renderedPrSummaryFootnoteOwner, owner)) return;
        // Retire callbacks immediately, even if a hidden body has yet to lay out.
        _prSummaryFootnoteOwner = owner;
        _renderDirty = true;
        _canReusePrefix = false;
        if (this.IsAttachedToVisualTree() && IsEffectivelyVisible) EnsureRendered();
    }

    private Func<bool>? CapturePrSummaryFootnoteOwner(string source) =>
        Name == "PrSummaryFootnoteBody" && Turn is null && !IsStreamingReply && !InertAttachment &&
        !InsideMarkdownDisclosure && this.IsAttachedToVisualTree() && IsEffectivelyVisible &&
        PullRequestDescription is { Body: { Length: > 0 } body } &&
        (source.Contains("[^", StringComparison.Ordinal) || source.StartsWith("<!-- ", StringComparison.Ordinal)) &&
        string.Equals(source, body, StringComparison.Ordinal) &&
        _prSummaryFootnoteOwner is { } owner && owner() ? owner : null;

    // Leading, column-zero, one-line plain metadata only. No scanning ahead,
    // HTML interpretation, source masking, or changed offset/line numbering.
    private bool IsOwnedLeadingPrSummaryComment(string source, string line, int row)
    {
        if (row != 0 || line.Length is < 10 or > 512 ||
            !line.StartsWith("<!-- ", StringComparison.Ordinal) || !line.EndsWith(" -->", StringComparison.Ordinal) ||
            !source.StartsWith(line, StringComparison.Ordinal) ||
            _renderedPrSummaryFootnoteOwner is not { } owner || !OwnsRenderedPrSummaryFootnote(owner))
            return false;
        var metadata = line.AsSpan(5, line.Length - 9);
        if (metadata.IsWhiteSpace() || metadata.Contains("--", StringComparison.Ordinal)) return false;
        foreach (var ch in metadata)
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is ' ' or '-' or '_' or '.')) return false;
        return true;
    }

    private bool OwnsRenderedPrSummaryFootnote(Func<bool> owner) =>
        ReferenceEquals(_renderedPrSummaryFootnoteOwner, owner) &&
        ReferenceEquals(CapturePrSummaryFootnoteOwner(SourceText ?? ""), owner);
}
