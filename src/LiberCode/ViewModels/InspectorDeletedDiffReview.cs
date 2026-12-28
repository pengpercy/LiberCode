using System.Globalization;
using LiberCode.Core.Git;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record DeletedDiffReview(string Path, int OldNumber, Func<bool> Current,
        Func<string, FileReviewComment?> Create);

    internal DeletedDiffReview? CaptureDeletedDiffReview(DiffFileGroupViewModel file, DiffLine line)
    {
        // A passive literal note on an exact old-side row, not a request to
        // read an old version or to apply/anchor a patch anywhere else.
        if (file is not { Status: "M", IsBinary: false } || file.ReviewEntry is
                { PathIsWorkingDirectoryRelative: true } or { IsGitLink: true } or
                { LineCountsUnavailable: true } or { OmitsDisplayedLines: true } ||
            file.IgnoreWhitespaceInPreview || file.ShowsFullVersions || line.Marker != "-" ||
            file.Lines.Count != file.ReviewEntry.Lines.Count || file.ReviewEntry.ReviewHunks.Count == 0 ||
            _diffProjectionScope is not { } scope || CurrentProject is not { IsRemote: false } project)
            return null;

        var entry = file.ReviewEntry;
        var index = -1;
        for (var i = 0; i < file.Lines.Count; i++)
            if (ReferenceEquals(file.Lines[i], line)) { index = i; break; }
        if (index < 0 || !Original(index, "-", out var oldNumber)) return null;
        var candidates = entry.ReviewHunks.Where(hunk => hunk.FirstRow >= 0 && hunk.RowCount > 0 &&
            hunk.FirstRow <= index && hunk.RowCount <= file.Lines.Count - hunk.FirstRow &&
            index - hunk.FirstRow < hunk.RowCount).ToArray();
        if (candidates.Length != 1) return null;
        var hunk = candidates[0];
        var contextIndex = -1;
        // A later original common row in the same admitted hunk proves this
        // deleted source line is not an EOF edge whose newline is ambiguous.
        for (var i = index + 1; i < hunk.FirstRow + hunk.RowCount; i++)
            if (file.Lines[i].Marker == " " && Original(i, " ", out _)) { contextIndex = i; break; }
        if (contextIndex < 0) return null;
        var following = file.Lines[contextIndex];
        var request = _diffRowsRequest;
        var visit = ComposerDraftVisit;
        var revision = file.RangeReviewRevision;
        var display = file.DisplayRows;
        bool Current() => _diffRowsRequest == request && ComposerDraftVisit == visit &&
            _diffProjectionScope == scope && ReferenceEquals(CurrentProject, project) && OwnsDiffLineCopy(file, line) &&
            !file.IgnoreWhitespaceInPreview && !file.ShowsFullVersions && file.RangeReviewRevision == revision &&
            ReferenceEquals(file.DisplayRows, display) && ReferenceEquals(file.ReviewEntry, entry) &&
            file.Lines.Count == entry.Lines.Count && contextIndex < file.Lines.Count &&
            ReferenceEquals(file.Lines[index], line) && ReferenceEquals(file.Lines[contextIndex], following) &&
            Original(index, "-", out var currentNumber) && currentNumber == oldNumber && Original(contextIndex, " ", out _);
        FileReviewComment? Create(string note) => Current()
            ? FileReviewComment.CreateDeletedReviewedLine(file.RelativePath, oldNumber, line.Source, note) : null;
        return Current() ? new(file.RelativePath, oldNumber, Current, Create) : null;

        bool Original(int row, string marker, out int number)
        {
            number = 0;
            var visible = file.Lines[row];
            var raw = entry.Lines[row];
            return visible.Marker == marker && visible.CutNote is null &&
                visible.Number == raw.LineNumber && visible.Marker == raw.Marker && visible.Source == raw.Content &&
                visible.MissingNewline == raw.MissingNewline && (marker != "-" || raw.MissingNewline == GitDiffMissingNewline.None) &&
                int.TryParse(visible.Number, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0 &&
                visible.Source.IndexOfAny(['\r', '\n', '\0']) < 0 &&
                file.DisplayRows.Any(candidate => ReferenceEquals(candidate, visible));
        }
    }
}
