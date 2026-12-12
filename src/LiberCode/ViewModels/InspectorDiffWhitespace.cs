using CommunityToolkit.Mvvm.ComponentModel;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty] private bool _ignoreDiffWhitespace;

    partial void OnIgnoreDiffWhitespaceChanged(bool value)
    {
        ApplyDiffWhitespacePresentation();
        OnPropertyChanged(nameof(DiffJumpRows));
    }

    private void ApplyDiffWhitespacePresentation()
    {
        foreach (var row in InspectorDiffFiles) row.IgnoreWhitespaceInPreview = IgnoreDiffWhitespace;
        if (InspectorDiffFiles.Count == 0 && DiffTotalAddedLabel.Length == 0) return;
        DiffTotalAddedLabel = FormatDiffCount("+", InspectorDiffFiles.Sum(row => row.DisplayAddedLines));
        DiffTotalRemovedLabel = FormatDiffCount("-", InspectorDiffFiles.Sum(row => row.DisplayRemovedLines));
    }
}

public sealed partial class DiffFileGroupViewModel
{
    private (IReadOnlyList<DiffLine> Lines, int NeutralPairs)? _whitespaceProjection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayLines), nameof(AddedLabel), nameof(RemovedLabel))]
    private bool _ignoreWhitespaceInPreview;

    private (IReadOnlyList<DiffLine> Lines, int NeutralPairs) WhitespaceProjection =>
        _whitespaceProjection ??= BuildWhitespaceProjection(Lines);

    public IReadOnlyList<DiffLine> DisplayLines => IgnoreWhitespaceInPreview ? WhitespaceProjection.Lines : Lines;
    internal int DisplayAddedLines => Math.Max(0, AddedLines - (IgnoreWhitespaceInPreview ? WhitespaceProjection.NeutralPairs : 0));
    internal int DisplayRemovedLines => Math.Max(0, RemovedLines - (IgnoreWhitespaceInPreview ? WhitespaceProjection.NeutralPairs : 0));

    private static (IReadOnlyList<DiffLine>, int) BuildWhitespaceProjection(IReadOnlyList<DiffLine> original)
    {
        // A safe presentation-only comparison: neutralize positionally paired
        // whitespace-only replacements in balanced runs. No re-diff, staging, or
        // guessing about which lines were paired in unequal-size change runs.
        List<DiffLine>? output = null;
        var pairs = 0;
        for (var start = 0; start < original.Count;)
        {
            if (!original[start].IsRemoval)
            {
                output?.Add(original[start]);
                start++;
                continue;
            }

            var startAddition = start;
            while (startAddition < original.Count && original[startAddition].IsRemoval) startAddition++;
            var end = startAddition;
            while (end < original.Count && original[end].IsAddition) end++;
            var deletions = startAddition - start;
            var additions = end - startAddition;
            if (deletions == additions && Contiguous(original, start, startAddition) &&
                Contiguous(original, startAddition, end))
            {
                var neutral = new bool[deletions];
                for (var i = 0; i < deletions; i++)
                    neutral[i] = WithoutWhitespaceEqual(original[start + i].Source, original[startAddition + i].Source);
                if (neutral.Any(value => value))
                {
                    output ??= original.Take(start).ToList();
                    for (var i = 0; i < deletions; i++)
                        if (!neutral[i]) output.Add(original[start + i]);
                    for (var i = 0; i < additions; i++)
                    {
                        var added = original[startAddition + i];
                        if (neutral[i]) { output.Add(added with { Marker = " " }); pairs++; }
                        else output.Add(added);
                    }
                    start = end;
                    continue;
                }
            }
            if (output is not null)
                for (var i = start; i < end; i++) output.Add(original[i]);
            start = end;
        }
        return ((IReadOnlyList<DiffLine>?)output ?? original, pairs);
    }

    private static bool Contiguous(IReadOnlyList<DiffLine> rows, int start, int end)
    {
        if (!int.TryParse(rows[start].Number, out var first)) return false;
        for (var i = start + 1; i < end; i++)
            if (!int.TryParse(rows[i].Number, out var line) || line != first + (long)(i - start)) return false;
        return true;
    }

    private static bool WithoutWhitespaceEqual(string left, string right)
    {
        var a = 0;
        var b = 0;
        while (true)
        {
            while (a < left.Length && char.IsWhiteSpace(left[a])) a++;
            while (b < right.Length && char.IsWhiteSpace(right[b])) b++;
            if (a == left.Length || b == right.Length) return a == left.Length && b == right.Length;
            if (left[a++] != right[b++]) return false;
        }
    }
}
