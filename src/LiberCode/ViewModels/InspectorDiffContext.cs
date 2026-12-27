using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Core.Git;

namespace LiberCode.ViewModels;

public sealed class DiffContextOffer(GitDiffContextGap gap)
{
    internal GitDiffContextGap Gap => gap;
    public string Label => string.Format(CultureInfo.CurrentCulture, UiText.T("展开 {0} 行未更改的代码"), gap.Count);
}

public sealed partial class DiffFileGroupViewModel
{
    [ObservableProperty] private bool _isDiffSourceUnavailable;
    private IReadOnlyList<object>? _displayRows;
    internal long RangeReviewRevision { get; private set; }
    private readonly bool _deferBodyPresentation;
    private IReadOnlyList<object>? _presentedRows;

    // Keep the headers and raw patch available independently of visual-body creation.
    public IReadOnlyList<object> PresentedRows => _deferBodyPresentation ? _presentedRows ?? [] : DisplayRows;

    internal bool IsDiffBodyPresentationPending => _deferBodyPresentation && _presentedRows is null &&
        IsExpanded && IsShown && !IsBinary && Lines.Count > 0;

    internal void PresentDiffBody()
    {
        if (!IsDiffBodyPresentationPending) return;
        _presentedRows = DisplayRows;
        OnPropertyChanged(nameof(PresentedRows));
    }

    // Presentation only. Review, staging and whitespace counts still consume the original patch.
    public IReadOnlyList<object> DisplayRows => _displayRows ??= CreateDisplayRows();

    private IReadOnlyList<object> CreateDisplayRows()
    {
        var lines = DisplayLines;
        if (!OffersFullVersions || !CanVerifyFullVersionSource) return lines;
        var gaps = GitDiffContextGap.Find(ReviewEntry);
        if (gaps.Count == 0) return lines;
        var rows = new ObservableCollection<object>();
        var next = 0;
        foreach (var line in lines)
        {
            rows.Add(line);
            // Whitespace-neutral pairs are synthetic context, never gap edges.
            if (next < gaps.Count && ReferenceEquals(line, Lines[gaps[next].BeforeIndex]))
                rows.Add(new DiffContextOffer(gaps[next++]));
        }
        return rows;
    }

    internal bool OffersContext(DiffContextOffer offer) =>
        _displayRows is ObservableCollection<object> rows && rows.Contains(offer);

    internal void RevealContext(DiffContextOffer offer, IReadOnlyList<GitFileDiffLine> context)
    {
        if (_displayRows is not ObservableCollection<object> rows) return;
        var index = rows.IndexOf(offer);
        if (index < 0) return;
        // Insert into the existing collection so unrelated mounted selections survive.
        rows.RemoveAt(index);
        foreach (var line in context) rows.Insert(index++, new DiffLine(line.LineNumber, " ", line.Content));
    }

    internal void ResetDiffContext()
    {
        IsDiffSourceUnavailable = false;
        if (_displayRows is not ObservableCollection<object> rows) return;
        // Revoke even unopened offers on refresh, but retain every original line and its
        // mounted control. Only the known intervals between adjacent context edges can vary.
        var index = 0;
        foreach (var gap in GitDiffContextGap.Find(ReviewEntry))
        {
            while (index < rows.Count && !ReferenceEquals(rows[index], Lines[gap.BeforeIndex])) index++;
            if (++index >= rows.Count) return;
            if (rows[index] is DiffContextOffer) rows[index] = new DiffContextOffer(gap);
            else
            {
                for (var i = 0; i < gap.Count; i++) rows.RemoveAt(index);
                rows.Insert(index, new DiffContextOffer(gap));
            }
        }
    }

    partial void OnIgnoreWhitespaceInPreviewChanged(bool value)
    {
        RangeReviewRevision++;
        _displayRows = null;
        _presentedRows = null;
        OnPropertyChanged(nameof(DisplayRows));
        OnPropertyChanged(nameof(PresentedRows));
    }

    partial void OnIsExpandedChanged(bool value)
    {
        RangeReviewRevision++;
        if (!value) ResetDiffContext();
    }

    partial void OnFullVersionsChanged(GitDiffFileVersions? value) => RangeReviewRevision++;

    partial void OnIsShownChanged(bool value)
    {
        RangeReviewRevision++;
        if (!value) ResetDiffContext();
    }
}
