using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly record struct DiffDisclosureScope(string? Conversation, string Directory, string CompareRef);
    private readonly record struct DiffDisclosureKey(DiffDisclosureScope Scope, string Path, bool ProjectRelative);

    private DiffDisclosureScope? _diffProjectionScope;

    internal bool OwnsDiffLineCopy(DiffFileGroupViewModel file, DiffLine line) =>
        OwnsDiffContent(file) && file.DisplayRows.Any(item => ReferenceEquals(item, line));

    internal sealed record DiffLineReview(string Path, int Number, string Source, Func<bool> Current);

    internal DiffLineReview? CaptureDiffLineReview(DiffFileGroupViewModel file, DiffLine line)
    {
        if (file is not { Status: "M", IsBinary: false } || file.ReviewEntry is
                { PathIsWorkingDirectoryRelative: true } or { IsGitLink: true } or
                { LineCountsUnavailable: true } or { OmitsDisplayedLines: true } ||
            line.Marker is not ("+" or " ") || line.CutNote is not null ||
            !int.TryParse(line.Number, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0 ||
            !file.Lines.Any(candidate => ReferenceEquals(candidate, line)) ||
            _diffProjectionScope is not { } scope || CurrentProject is not { IsRemote: false } project)
            return null;

        var request = _diffRowsRequest;
        var visit = ComposerDraftVisit;
        bool Current() => _diffRowsRequest == request && ComposerDraftVisit == visit &&
            _diffProjectionScope == scope && ReferenceEquals(CurrentProject, project) &&
            OwnsDiffLineCopy(file, line);
        return Current() ? new(file.RelativePath, number, line.Source, Current) : null;
    }

    internal sealed record DiffRangeReview(string Path, int Anchor, int First, int Last,
        Func<bool> Current, Func<int, int, string, FileReviewComment?> Create);

    internal DiffRangeReview? CaptureDiffRangeReview(DiffFileGroupViewModel file, DiffLine line)
    {
        if (file.IgnoreWhitespaceInPreview || file.ShowsFullVersions ||
            CaptureDiffLineReview(file, line) is not { } single ||
            file.ReviewEntry.ReviewHunks.Count == 0 || file.Lines.Count != file.ReviewEntry.Lines.Count)
            return null;

        var index = -1;
        for (var i = 0; i < file.Lines.Count; i++)
            if (ReferenceEquals(file.Lines[i], line)) { index = i; break; }
        var candidates = file.ReviewEntry.ReviewHunks.Where(hunk => hunk.FirstRow >= 0 &&
            hunk.RowCount > 0 && hunk.FirstRow <= index &&
            hunk.RowCount <= file.Lines.Count - hunk.FirstRow &&
            index - hunk.FirstRow < hunk.RowCount).ToArray();
        if (candidates.Length != 1) return null;
        var hunk = candidates[0];
        var firstIndex = index;
        var lastIndex = index;
        bool Admits(int row, int number)
        {
            var visible = file.Lines[row];
            var raw = file.ReviewEntry.Lines[row];
            return visible.Marker is "+" or " " && visible.CutNote is null &&
                visible.Number == raw.LineNumber && visible.Marker == raw.Marker && visible.Source == raw.Content &&
                int.TryParse(visible.Number, NumberStyles.None, CultureInfo.InvariantCulture, out var actual) &&
                actual == number && actual > 0 && !visible.Source.Contains('\0') &&
                file.DisplayRows.Any(item => ReferenceEquals(item, visible));
        }
        if (!Admits(index, single.Number)) return null;
        // Only contiguous original right-side rows. Deleted, clipped, synthetic
        // context, hidden whitespace pairs and other hunk receipts are barriers.
        while (firstIndex > hunk.FirstRow && Admits(firstIndex - 1, single.Number - (index - firstIndex) - 1))
            firstIndex--;
        while (lastIndex < hunk.FirstRow + hunk.RowCount - 1 &&
               (long)single.Number + (lastIndex - index) + 1 <= int.MaxValue &&
               Admits(lastIndex + 1, single.Number + (lastIndex - index) + 1))
            lastIndex++;
        if (firstIndex == lastIndex) return null;
        var min = single.Number - (index - firstIndex);
        var max = single.Number + (lastIndex - index);
        var revision = file.RangeReviewRevision;
        var display = file.DisplayRows;
        var captured = file.Lines.Skip(firstIndex).Take(lastIndex - firstIndex + 1).ToArray();
        bool Current() => single.Current() && !file.IgnoreWhitespaceInPreview && !file.ShowsFullVersions &&
            file.RangeReviewRevision == revision && ReferenceEquals(file.DisplayRows, display) &&
            captured.All(row => file.DisplayRows.Any(candidate => ReferenceEquals(row, candidate)));
        FileReviewComment? Create(int start, int end, string note)
        {
            var first = Math.Min(start, end);
            var last = Math.Max(start, end);
            if (!Current() || first < min || last > max || first > single.Number || last < single.Number ||
                first == last || (long)last - first >= FileReviewComment.MaximumSelectedLines) return null;
            return FileReviewComment.CreateReviewedRange(single.Path, first,
                captured.Skip(first - min).Take(last - first + 1).Select(row => row.Source).ToArray(), note);
        }
        return Current() ? new(single.Path, single.Number, min, max, Current, Create) : null;
    }

    internal sealed record DiffReplacementReview(string Path, int OldNumber, int NewNumber,
        DiffLine Before, DiffLine After, Func<bool> Current, Func<string, FileReviewComment?> Create);

    internal DiffReplacementReview? CaptureDiffReplacementReview(DiffFileGroupViewModel file, DiffLine line)
    {
        // A separate passive clipboard receipt for exactly one original
        // -/+ pair, not authority to review, open or write any old source path.
        if (line.Marker != "+" || file.IgnoreWhitespaceInPreview || file.ShowsFullVersions ||
            CaptureDiffLineReview(file, line) is not { } single ||
            file.ReviewEntry.ReviewHunks.Count == 0 || file.Lines.Count != file.ReviewEntry.Lines.Count)
            return null;
        var index = -1;
        for (var i = 0; i < file.Lines.Count; i++)
            if (ReferenceEquals(file.Lines[i], line)) { index = i; break; }
        if (index <= 0) return null;
        var candidates = file.ReviewEntry.ReviewHunks.Where(hunk => hunk.FirstRow >= 0 &&
            hunk.RowCount >= 2 && hunk.FirstRow < index &&
            hunk.RowCount <= file.Lines.Count - hunk.FirstRow &&
            index - hunk.FirstRow < hunk.RowCount).ToArray();
        if (candidates.Length != 1) return null;
        var hunk = candidates[0];
        var end = hunk.FirstRow + hunk.RowCount;
        // An adjacent deletion/addition is ambiguous in a longer change run.
        // Require original context on both sides. In particular, an end-of-
        // hunk pair cannot infer absent EOF-newline metadata from this view.
        if (index - 1 <= hunk.FirstRow || index + 1 >= end ||
            !Original(index - 2, " ", out _) || !Original(index + 1, " ", out _) ||
            !Original(index - 1, "-", out var oldNumber) ||
            !Original(index, "+", out var newNumber) || newNumber != single.Number)
            return null;
        var before = file.Lines[index - 1];
        var entry = file.ReviewEntry;
        var display = file.DisplayRows;
        var revision = file.RangeReviewRevision;
        bool Current() => single.Current() && !file.IgnoreWhitespaceInPreview && !file.ShowsFullVersions &&
            file.RangeReviewRevision == revision && ReferenceEquals(file.DisplayRows, display) &&
            ReferenceEquals(file.ReviewEntry, entry) && file.Lines.Count == entry.Lines.Count &&
            index < file.Lines.Count && ReferenceEquals(file.Lines[index - 1], before) &&
            ReferenceEquals(file.Lines[index], line) &&
            Original(index - 2, " ", out _) && Original(index + 1, " ", out _) &&
            Original(index - 1, "-", out var currentOld) && currentOld == oldNumber &&
            Original(index, "+", out var currentNew) && currentNew == newNumber;
        FileReviewComment? Create(string note) => Current()
            ? FileReviewComment.CreateReviewedReplacementPair(single.Path, oldNumber, newNumber, before.Source, line.Source, note)
            : null;
        return Current() ? new(single.Path, oldNumber, newNumber, before, line, Current, Create) : null;

        bool Original(int row, string marker, out int number)
        {
            number = 0;
            var visible = file.Lines[row];
            var raw = file.ReviewEntry.Lines[row];
            return visible.Marker == marker && visible.CutNote is null &&
                visible.Number == raw.LineNumber && visible.Marker == raw.Marker && visible.Source == raw.Content &&
                int.TryParse(visible.Number, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0 &&
                visible.Source.IndexOfAny(['\r', '\n', '\0']) < 0 &&
                file.DisplayRows.Any(candidate => ReferenceEquals(candidate, visible));
        }
    }

    private bool OwnsDiffContent(DiffFileGroupViewModel file) =>
        DiffEntryStillCurrent() && !IsDiffLoading && !IsImportedPreview && !IsOrchestrationClosing &&
        _diffProjectionScope is { } scope && ComposerContextId == scope.Conversation &&
        ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, scope.Directory) &&
        (ActiveThread is not { } thread || !_archivedThreads.Contains(thread.ThreadId) &&
            _delegations.FindByChild(thread.ThreadId) is null) &&
        file.IsShown && file.IsExpanded && InspectorDiffFiles.Contains(file);

    // Only projected untracked rows can sleep here; they cannot be acted on
    // until a definitive same-scope scan puts them back in the visible list.
    private readonly Dictionary<(string Path, bool ProjectRelative), DiffFileGroupViewModel> _dormantDiffRows = new();
    private readonly Dictionary<DiffDisclosureKey, bool> _diffDisclosures = new();

    [RelayCommand]
    private Task OpenPrimaryDiffFileAsync(DiffFileGroupViewModel? row)
    {
        if (row is { OffersFilePreview: true }) return OpenDiffFilePreviewAsync(row);
        // Deleted or out-of-scope files still offer their inline diff only.
        ToggleDiffFileExpanded(row);
        return Task.CompletedTask;
    }

    [RelayCommand]
    private async Task OpenDiffFilePreviewAsync(DiffFileGroupViewModel? row)
    {
        if (row?.PreviewPath is not { } full || _diffProjectionScope is not { } scope) return;
        var request = _diffRowsRequest;
        bool StillCurrent() => DiffEntryStillCurrent() && request == _diffRowsRequest &&
            _diffProjectionScope == scope && ComposerContextId == scope.Conversation &&
            ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, scope.Directory) &&
            InspectorDiffFiles.Contains(row);
        if (!StillCurrent()) return;

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(full, scope.Directory, [scope.Directory], timeout.Token)
                    is not null)
            {
                if (StillCurrent())
                    await OpenFileInRightPanelAsync(new InlineFileReference(Path.GetFileName(full), full, null, "", ""));
                return;
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            // A stale or inaccessible preview is never routed to the external editor.
        }

        if (StillCurrent()) ShowInspectorFeedback(UiText.T("无法读取当前项目文件"));
    }

    [RelayCommand]
    private Task ToggleDiffFileVersionsAsync(DiffFileGroupViewModel? row) => ReadDiffSourceAsync(row, null, null);

    internal Task ExpandDiffContextAsync(DiffFileGroupViewModel row, DiffContextOffer offer, Func<bool> mounted) =>
        ReadDiffSourceAsync(row, offer, mounted);

    private async Task ReadDiffSourceAsync(DiffFileGroupViewModel? row, DiffContextOffer? offer, Func<bool>? mounted)
    {
        if (row is not { OffersFullVersions: true, CheckoutRoot: { } checkout, BaselineObject: { } baseline, FullVersionPath: { } file } ||
            !row.IsExpanded || row.IsReadingFullVersions || _diffProjectionScope is not { } scope) return;
        var request = _diffRowsRequest;
        bool StillCurrent() => DiffEntryStillCurrent() && request == _diffRowsRequest && _diffProjectionScope == scope &&
            ComposerContextId == scope.Conversation && ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, scope.Directory) &&
            InspectorDiffFiles.Contains(row) && row.IsExpanded &&
            (row.Status != "R" || OwnsDiffContent(row)) &&
            (offer is null || OwnsDiffContent(row) && row.OffersContext(offer) && mounted?.Invoke() == true);
        if (!StillCurrent()) return;
        if (offer is null && row.FullVersions is not null)
        {
            row.FullVersions = null;
            return;
        }

        row.IsFullVersionSourceStale = false;
        row.IsDiffSourceUnavailable = false;
        row.IsReadingFullVersions = true;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var sides = row.Status switch
            {
                "A" => GitDiffVersionSides.Added,
                "D" => GitDiffVersionSides.Deleted,
                _ => GitDiffVersionSides.Both
            };
            var versions = await _gitWorkspace.ReadWorkspaceDiffFileVersionsAsync(scope.Directory, checkout, baseline,
                file, timeout.Token, sides, row.FullVersionPreviousPath);
            if (row.Status == "R") timeout.Token.ThrowIfCancellationRequested();
            if (StillCurrent())
            {
                if (versions is null) RejectRead(stale: false);
                else if (offer is not null)
                {
                    if (offer.Gap.Read(row.ReviewEntry, versions) is { } context)
                        row.RevealContext(offer, context);
                    else RejectRead(stale: true);
                }
                else if (row.CanVerifyFullVersionSource && !MatchesReviewedSource(versions))
                    RejectRead(stale: true);
                else row.FullVersions = versions;
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            if (StillCurrent()) RejectRead(stale: false);
        }
        finally { row.IsReadingFullVersions = false; }

        bool MatchesReviewedSource(GitDiffFileVersions versions) =>
            row.Status == "R" && row is { RemovedLines: 0, AddedLines: 0 }
                ? string.Equals(versions.OldContents, versions.NewContents, StringComparison.Ordinal)
                : GitDiffFullSourceIdentity.Matches(versions, row.ReviewSourceRows, row.RemovedLines, row.AddedLines);

        void RejectRead(bool stale)
        {
            // Losing access is not proof of an edit, but neither case can keep earlier
            // context or full panes alive on the same owner.
            row.ResetDiffContext();
            row.FullVersions = null;
            row.IsFullVersionSourceStale = stale;
            row.IsDiffSourceUnavailable = !stale;
            if (!stale) ShowInspectorFeedback(UiText.T("无法读取当前项目文件"));
        }
    }

    private void SetDiffFileExpanded(DiffFileGroupViewModel row, bool expanded)
    {
        row.IsExpanded = expanded;
        if (!expanded)
        {
            row.FullVersions = null;
            row.IsFullVersionSourceStale = false;
        }
        if (_diffProjectionScope is not { Conversation: { } conversation } scope ||
            !string.Equals(conversation, ComposerContextId, StringComparison.Ordinal)) return;

        // Window-only, just explicit choices; cache the exact path even while it is absent.
        var key = new DiffDisclosureKey(scope, row.RelativePath, row.PathIsWorkingDirectoryRelative);
        if (InspectorDiffFiles.Count(candidate => candidate.RelativePath == row.RelativePath &&
                candidate.PathIsWorkingDirectoryRelative == row.PathIsWorkingDirectoryRelative) > 1)
        {
            _diffDisclosures.Remove(key);
            return;
        }
        const int capacity = 512;
        if (_diffDisclosures.Count == capacity && !_diffDisclosures.ContainsKey(key))
            _diffDisclosures.Remove(_diffDisclosures.Keys.First());
        _diffDisclosures[key] = expanded;
    }

    private void ApplyInspectorDiffRows(string directory, string compareRef, IReadOnlyList<GitFileDiffEntry> entries,
        string? checkoutRoot, string? baselineObject = null) =>
        ReconcileInspectorDiffRows(directory, compareRef, entries, checkoutRoot, baselineObject, incomplete: false);

    // Reconcile only the loaded, finite snapshot. Do not reuse a view model from
    // another conversation/checkout/ref, even if it shows the same relative path.
    private void ReconcileInspectorDiffRows(string directory, string compareRef, IReadOnlyList<GitFileDiffEntry> entries,
        string? checkoutRoot, string? baselineObject, bool incomplete)
    {
        var scope = new DiffDisclosureScope(ComposerContextId, directory, compareRef);
        if (_diffProjectionScope != scope)
        {
            _dormantDiffRows.Clear();
            _diffProjectionScope = scope;
            InspectorDiffFiles.Clear();
        }

        var existing = InspectorDiffFiles
            .GroupBy(row => (row.RelativePath, row.PathIsWorkingDirectoryRelative))
            .ToDictionary(group => group.Key, group => new Queue<DiffFileGroupViewModel>(group));
        var repeated = existing.Where(pair => pair.Value.Count > 1).Select(pair => pair.Key).ToHashSet();
        repeated.UnionWith(entries.GroupBy(entry => (entry.RelativePath, entry.PathIsWorkingDirectoryRelative))
            .Where(group => group.Skip(1).Any()).Select(group => group.Key));
        var exact = DiffSnapshotVariant.Instance;
        var repeatedOld = InspectorDiffFiles.Where(row => repeated.Contains((row.RelativePath, row.PathIsWorkingDirectoryRelative)))
            .GroupBy(row => row.ReviewEntry, exact)
            .ToDictionary(group => group.Key, group => new Queue<DiffFileGroupViewModel>(group), exact);
        var oldCounts = repeatedOld.ToDictionary(pair => pair.Key, pair => pair.Value.Count, exact);
        var newCounts = entries.Where(entry => repeated.Contains((entry.RelativePath, entry.PathIsWorkingDirectoryRelative)))
            .GroupBy(entry => entry, exact).ToDictionary(group => group.Key, group => group.Count(), exact);
        foreach (var (path, projectRelative) in repeated)
        {
            _diffDisclosures.Remove(new(scope, path, projectRelative));
            _dormantDiffRows.Remove((path, projectRelative));
        }
        var firstSnapshot = InspectorDiffFiles.Count == 0;
        var desired = new DiffFileGroupViewModel[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            // Resolve each Git path against its own origin without widening the local preview scope.
            var pathRoot = entry.PathIsWorkingDirectoryRelative ? directory : checkoutRoot;
            var scopedPath = !entry.IsGitLink && pathRoot is not null &&
                WorkspaceFilePreviewRoute.Resolve(entry.RelativePath, pathRoot, [directory]) is
                    { Kind: WorkspaceFilePreviewKind.File, Path: { } resolved } ? resolved : null;
            var previewPath = entry.Status == "D" ? null : scopedPath;
            var versionPath = scopedPath is not null && checkoutRoot is not null
                ? Path.GetRelativePath(checkoutRoot, scopedPath).Replace(Path.DirectorySeparatorChar, '/') : null;
            // Both names must lie in this project. The old name is looked up
            // only in the pinned Git tree, not in today's working directory.
            var previousVersionPath = entry is { Status: "R", PathIsWorkingDirectoryRelative: false, IsGitLink: false,
                    PreviousPath: { Length: > 0 } oldPath } && versionPath is not null && checkoutRoot is not null &&
                !string.Equals(oldPath, entry.RelativePath, StringComparison.Ordinal) &&
                WorkspaceFilePreviewRoute.Resolve(oldPath, checkoutRoot, [directory]).Kind == WorkspaceFilePreviewKind.File
                    ? oldPath : null;
            var key = (entry.RelativePath, entry.PathIsWorkingDirectoryRelative);
            DiffFileGroupViewModel? previous;
            if (repeated.Contains(key))
            {
                // Equivalent duplicates have only an occurrence order. If the
                // multiplicity changes, don't assign a departed row's disclosure
                // to an indistinguishable survivor.
                previous = oldCounts.TryGetValue(entry, out var oldCount) &&
                    newCounts[entry] == oldCount && repeatedOld[entry].TryDequeue(out var exactRow)
                    ? exactRow : null;
            }
            else
                previous = existing.TryGetValue(key, out var matching) && matching.TryDequeue(out var row)
                    ? row
                    : !incomplete && _dormantDiffRows.Remove(key, out var dormant) ? dormant : null;
            if (previous is not null)
            {
                previous.ResetDiffContext();
                previous.FullVersions = null;
                previous.IsFullVersionSourceStale = false;
            }
            var expanded = previous?.IsExpanded ??
                (_diffDisclosures.TryGetValue(new(scope, entry.RelativePath, entry.PathIsWorkingDirectoryRelative), out var remembered)
                    ? remembered : firstSnapshot && i == 0);
            desired[i] = previous is not null && Matches(previous, entry, previewPath, checkoutRoot, baselineObject, versionPath, previousVersionPath)
                ? previous
                : new DiffFileGroupViewModel(entry, expanded, previewPath,
                    previewPath is null ? null : Path.GetRelativePath(directory, previewPath).Replace(Path.DirectorySeparatorChar, '/'),
                    checkoutRoot, baselineObject, versionPath, previousVersionPath,
                    deferBodyPresentation: !IsStaticPreview && CurrentProject?.IsRemote != true);
        }

        var keep = desired.ToHashSet();
        if (incomplete)
        {
            const int maximumDormantRows = 120; // Native untracked preview limit.
            foreach (var row in InspectorDiffFiles)
            {
                if (_dormantDiffRows.Count >= maximumDormantRows) break;
                if (row.PathIsWorkingDirectoryRelative && !keep.Contains(row) && !repeated.Contains((row.RelativePath, true)))
                {
                    row.FullVersions = null;
                    _dormantDiffRows.TryAdd((row.RelativePath, true), row);
                }
            }
        }
        else
        {
            // A definitive absence is a deletion, not another provisional gap.
            _dormantDiffRows.Clear();
        }

        _diffTotalsAreProvisional = incomplete;
        _publishingDiffRows = true;
        try { MoveDiffRows(InspectorDiffFiles, desired, keep); }
        finally { _publishingDiffRows = false; }
        ApplyDiffWhitespacePresentation();
        UpdateDiffTestFileVisibility();
        RefreshReviewOrder(keep);
    }

    private int _diffBodyFrameRequest;
    internal int? CurrentDiffBodyFrameRequest =>
        _diffBodyFrameRequest == _workspaceRequest ? _diffBodyFrameRequest : null;

    private bool _publishingDiffRows;
    private ObservableCollection<DiffFileGroupViewModel>? _reviewDiffFiles;

    // Preserve the source snapshot order and its exact row objects for commands,
    // comparisons and disclosure. Only the native review list groups by directory.
    public IReadOnlyList<DiffFileGroupViewModel> ReviewDiffFiles
    {
        get
        {
            if (_reviewDiffFiles is not null) return _reviewDiffFiles;
            _reviewDiffFiles = [];
            InspectorDiffFiles.CollectionChanged += (_, _) =>
            {
                if (!_publishingDiffRows) RefreshReviewOrder();
            };
            RefreshReviewOrder();
            return _reviewDiffFiles;
        }
    }

    // This is a window-local reading order, not a change to the underlying Git snapshot.
    private bool _sourceFirstDiff;
    public bool SourceFirstDiff
    {
        get => _sourceFirstDiff;
        set
        {
            if (SetProperty(ref _sourceFirstDiff, value)) RefreshReviewOrder();
        }
    }

    private void RefreshReviewOrder(HashSet<DiffFileGroupViewModel>? keep = null)
    {
        if (_reviewDiffFiles is null) return;
        // Stable ordering preserves e.g. distinct delete/add entries under the same path.
        IReadOnlyList<DiffFileGroupViewModel> rows = SourceFirstDiff
            ? DiffSourceOrder.Order(InspectorDiffFiles, static row => row.ReviewEntry, static row => row.ChangeKind)
            : InspectorDiffFiles;
        var ordered = DiffReviewOrder.GroupByDirectory(rows, static row => row.RelativePath);
        MoveDiffRows(_reviewDiffFiles, ordered, keep ?? InspectorDiffFiles.ToHashSet());
    }

    private static void MoveDiffRows(ObservableCollection<DiffFileGroupViewModel> target,
        IReadOnlyList<DiffFileGroupViewModel> desired, HashSet<DiffFileGroupViewModel> keep)
    {
        for (var i = target.Count - 1; i >= 0; i--)
            if (!keep.Contains(target[i])) target.RemoveAt(i);

        for (var i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], desired[i])) continue;
            var index = i == target.Count ? -1 : target.IndexOf(desired[i]);
            if (index < 0) target.Insert(i, desired[i]);
            else target.Move(index, i);
        }
    }

    // Use immutable source metadata and lines rather than projected colors,
    // whitespace visibility, coordinates or Git path alone.
    private sealed class DiffSnapshotVariant : IEqualityComparer<GitFileDiffEntry>
    {
        internal static readonly DiffSnapshotVariant Instance = new();
        private static readonly IReadOnlyList<GitFileDiffLine> NoLines = Array.Empty<GitFileDiffLine>();
        private static GitFileDiffEntry Metadata(GitFileDiffEntry entry) => entry with
            { Lines = NoLines, ReviewHunks = Array.Empty<GitDiffReviewHunk>() };

        public bool Equals(GitFileDiffEntry? left, GitFileDiffEntry? right) =>
            ReferenceEquals(left, right) || left is not null && right is not null &&
            Metadata(left) == Metadata(right) && left.Lines.SequenceEqual(right.Lines) &&
            left.ReviewHunks.SequenceEqual(right.ReviewHunks);

        public int GetHashCode(GitFileDiffEntry entry)
        {
            var hash = new HashCode();
            hash.Add(Metadata(entry));
            foreach (var line in entry.Lines)
                hash.Add(line);
            foreach (var hunk in entry.ReviewHunks)
                hash.Add(hunk);
            return hash.ToHashCode();
        }
    }

    private static bool Matches(DiffFileGroupViewModel row, GitFileDiffEntry entry, string? previewPath,
        string? checkoutRoot, string? baselineObject, string? versionPath, string? previousVersionPath)
    {
        if (row.Status != entry.Status || row.IsBinary != entry.IsBinary || row.PreviousPath != entry.PreviousPath ||
            row.LineCountsUnavailable != entry.LineCountsUnavailable ||
            row.ReviewEntry.OmitsDisplayedLines != entry.OmitsDisplayedLines || row.ReviewEntry.IsGitLink != entry.IsGitLink ||
            !row.ReviewEntry.ReviewHunks.SequenceEqual(entry.ReviewHunks) ||
            row.IsNowExecutable != entry.IsNowExecutable || row.BaselineObject != baselineObject ||
            !ProjectWorkspace.PathComparer.Equals(row.FullVersionPath, versionPath) ||
            !string.Equals(row.FullVersionPreviousPath, previousVersionPath, StringComparison.Ordinal) ||
            !ProjectWorkspace.PathComparer.Equals(row.CheckoutRoot, checkoutRoot) ||
            !ProjectWorkspace.PathComparer.Equals(row.PreviewPath, previewPath) ||
            row.AddedLines != entry.AddedLines ||
            row.RemovedLines != entry.RemovedLines || row.Lines.Count != entry.Lines.Count)
            return false;

        for (var i = 0; i < row.Lines.Count; i++)
        {
            var oldLine = row.Lines[i];
            var newLine = entry.Lines[i];
            if (oldLine.Number != newLine.LineNumber || oldLine.Marker != newLine.Marker || oldLine.Source != newLine.Content ||
                oldLine.MissingNewline != newLine.MissingNewline)
                return false;
        }
        return true;
    }
}
