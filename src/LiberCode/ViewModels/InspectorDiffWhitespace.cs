using CommunityToolkit.Mvvm.ComponentModel;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty] private bool _ignoreDiffWhitespace;
    private bool _diffTotalsAreProvisional;
    private int? _capturedPatchCountsRequest;
    [ObservableProperty] private string _capturedPatchCountsNotice = "";

    private void RetireCapturedPatchCounts()
    {
        _capturedPatchCountsRequest = null;
        CapturedPatchCountsNotice = "";
    }

    private void RefreshCapturedPatchCountsNotice()
    {
        CapturedPatchCountsNotice = _capturedPatchCountsRequest == _workspaceRequest &&
            !IgnoreDiffWhitespace && IsRightPanelOpen && IsDiffTab &&
            CurrentProject is { IsRemote: false } && !IsStaticPreview
            ? UiText.T("统计包含超出预览的已捕获差异行。") : "";
    }

    partial void OnIgnoreDiffWhitespaceChanged(bool value)
    {
        var request = _workspaceRequest;
        // Retire the raw-count explanation before transformed rows can publish.
        if (value) CapturedPatchCountsNotice = "";
        if (request != _workspaceRequest || IgnoreDiffWhitespace != value) return;
        ApplyDiffWhitespacePresentation();
        if (request != _workspaceRequest) return;
        OnPropertyChanged(nameof(DiffJumpRows));
        if (request == _workspaceRequest && IgnoreDiffWhitespace == value)
            RefreshCapturedPatchCountsNotice();
    }

    private void ApplyDiffWhitespacePresentation()
    {
        foreach (var row in InspectorDiffFiles) row.IgnoreWhitespaceInPreview = IgnoreDiffWhitespace;
        if (!_diffTotalsAreProvisional && InspectorDiffFiles.Count == 0 && DiffTotalAddedLabel.Length == 0) return;
        if (_diffTotalsAreProvisional || InspectorDiffFiles.Any(row => row.LineCountsUnavailable))
        {
            DiffTotalAddedLabel = "—";
            DiffTotalRemovedLabel = "";
            return;
        }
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
        // Keep original review rows intact for full-source validation. Never match
        // across Git context, gaps in line numbers, or pure insertions/deletions.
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
            var additions = end - startAddition;
            if (additions > 0 && Contiguous(original, start, startAddition) && Contiguous(original, startAddition, end))
            {
                var left = start;
                var right = startAddition;
                foreach (var (before, after) in MatchRows(original, start, startAddition, end))
                {
                    output ??= original.Take(start).ToList();
                    while (left < before) output.Add(original[left++]);
                    while (right < after) output.Add(original[right++]);
                    var prior = original[left++];
                    var next = original[right++];
                    output.Add(next with { Marker = " ", PreviousNumber = prior.Number,
                        MissingNewline = prior.MissingNewline | next.MissingNewline });
                    pairs++;
                }
                if (output is not null)
                {
                    while (left < startAddition) output.Add(original[left++]);
                    while (right < end) output.Add(original[right++]);
                }
                start = end;
                continue;
            }
            if (output is not null)
                for (var i = start; i < end; i++) output.Add(original[i]);
            start = end;
        }
        return ((IReadOnlyList<DiffLine>?)output ?? original, pairs);
    }

    private static IEnumerable<(int Before, int After)> MatchRows(IReadOnlyList<DiffLine> rows,
        int start, int middle, int end)
    {
        var removed = middle - start;
        var added = end - middle;
        if (removed == added)
        {
            for (var i = 0; i < removed; i++)
                if (rows[start + i].HasMissingNewline == rows[middle + i].HasMissingNewline &&
                    WithoutWhitespaceEqual(rows[start + i].Source, rows[middle + i].Source))
                    yield return (start + i, middle + i);
            yield break;
        }

        // Unequal runs can wrap a whole block. Bound work on the UI thread and
        // leave oversized runs literal. Intern local tokens so the longest common
        // subsequence compares integers, not a long source string for every cell.
        if (end - start > 256) yield break;
        var budget = 128 * 1024;
        var keys = new Dictionary<(string Text, bool MissingNewline), int>();
        var tokens = new int[end - start];
        for (var line = start; line < end; line++)
        {
            var text = rows[line].Source;
            if (text.Length > budget) yield break;
            budget -= text.Length;
            var key = (new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray()), rows[line].HasMissingNewline);
            if (!keys.TryGetValue(key, out var token)) keys.Add(key, token = keys.Count);
            tokens[line - start] = token;
        }

        var lengths = new int[removed + 1, added + 1];
        for (var i = removed - 1; i >= 0; i--)
            for (var j = added - 1; j >= 0; j--)
                lengths[i, j] = tokens[i] == tokens[removed + j]
                    ? lengths[i + 1, j + 1] + 1
                    : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);

        int left = 0, right = 0;
        while (left < removed && right < added)
        {
            if (tokens[left] == tokens[removed + right])
            {
                yield return (start + left, middle + right);
                left++;
                right++;
            }
            else if (lengths[left + 1, right] >= lengths[left, right + 1]) left++;
            else right++;
        }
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
