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
    private async Task ToggleDiffFileVersionsAsync(DiffFileGroupViewModel? row)
    {
        if (row is not { OffersFullVersions: true, CheckoutRoot: { } checkout, BaselineObject: { } baseline, FullVersionPath: { } file } ||
            !row.IsExpanded || row.IsReadingFullVersions || _diffProjectionScope is not { } scope) return;
        var request = _diffRowsRequest;
        bool StillCurrent() => DiffEntryStillCurrent() && request == _diffRowsRequest && _diffProjectionScope == scope &&
            ComposerContextId == scope.Conversation && ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, scope.Directory) &&
            InspectorDiffFiles.Contains(row) && row.IsExpanded;
        if (!StillCurrent()) return;
        if (row.FullVersions is not null)
        {
            row.FullVersions = null;
            return;
        }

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
                file, timeout.Token, sides);
            if (StillCurrent())
            {
                if (versions is not null) row.FullVersions = versions;
                else ShowInspectorFeedback(UiText.T("无法读取当前项目文件"));
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            if (StillCurrent()) ShowInspectorFeedback(UiText.T("无法读取当前项目文件"));
        }
        finally { row.IsReadingFullVersions = false; }
    }

    private void SetDiffFileExpanded(DiffFileGroupViewModel row, bool expanded)
    {
        row.IsExpanded = expanded;
        if (!expanded) row.FullVersions = null;
        if (_diffProjectionScope is not { Conversation: { } conversation } scope ||
            !string.Equals(conversation, ComposerContextId, StringComparison.Ordinal)) return;

        // Window-only, just explicit choices; cache the exact path even while it is absent.
        var key = new DiffDisclosureKey(scope, row.RelativePath, row.PathIsWorkingDirectoryRelative);
        const int capacity = 512;
        if (_diffDisclosures.Count == capacity && !_diffDisclosures.ContainsKey(key))
            _diffDisclosures.Remove(_diffDisclosures.Keys.First());
        _diffDisclosures[key] = expanded;
    }

    // Reconcile only the loaded, finite snapshot. Do not reuse a view model from
    // another conversation/checkout/ref, even if it shows the same relative path.
    private void ApplyInspectorDiffRows(string directory, string compareRef, IReadOnlyList<GitFileDiffEntry> entries,
        string? checkoutRoot, string? baselineObject = null)
    {
        var scope = new DiffDisclosureScope(ComposerContextId, directory, compareRef);
        if (_diffProjectionScope != scope)
        {
            _diffProjectionScope = scope;
            InspectorDiffFiles.Clear();
        }

        var existing = InspectorDiffFiles
            .GroupBy(row => (row.RelativePath, row.PathIsWorkingDirectoryRelative))
            .ToDictionary(group => group.Key, group => new Queue<DiffFileGroupViewModel>(group));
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
            var previous = existing.TryGetValue((entry.RelativePath, entry.PathIsWorkingDirectoryRelative), out var matching) && matching.TryDequeue(out var row)
                ? row
                : null;
            if (previous is not null) previous.FullVersions = null;
            var expanded = previous?.IsExpanded ??
                (_diffDisclosures.TryGetValue(new(scope, entry.RelativePath, entry.PathIsWorkingDirectoryRelative), out var remembered)
                    ? remembered : firstSnapshot && i == 0);
            desired[i] = previous is not null && Matches(previous, entry, previewPath, checkoutRoot, baselineObject, versionPath)
                ? previous
                : new DiffFileGroupViewModel(entry, expanded, previewPath,
                    previewPath is null ? null : Path.GetRelativePath(directory, previewPath).Replace(Path.DirectorySeparatorChar, '/'),
                    checkoutRoot, baselineObject, versionPath);
        }

        var keep = desired.ToHashSet();
        for (var i = InspectorDiffFiles.Count - 1; i >= 0; i--)
            if (!keep.Contains(InspectorDiffFiles[i]))
                InspectorDiffFiles.RemoveAt(i);

        // Existing rows can move to match the snapshot, but are not rebuilt.
        for (var i = 0; i < desired.Length; i++)
        {
            var index = InspectorDiffFiles.IndexOf(desired[i]);
            if (index < 0)
                InspectorDiffFiles.Insert(i, desired[i]);
            else if (index != i)
                InspectorDiffFiles.Move(index, i);
        }
        UpdateDiffTestFileVisibility();
    }

    private static bool Matches(DiffFileGroupViewModel row, GitFileDiffEntry entry, string? previewPath,
        string? checkoutRoot, string? baselineObject, string? versionPath)
    {
        if (row.Status != entry.Status || row.IsBinary != entry.IsBinary || row.PreviousPath != entry.PreviousPath ||
            row.IsNowExecutable != entry.IsNowExecutable || row.BaselineObject != baselineObject ||
            !ProjectWorkspace.PathComparer.Equals(row.FullVersionPath, versionPath) ||
            !ProjectWorkspace.PathComparer.Equals(row.CheckoutRoot, checkoutRoot) ||
            !ProjectWorkspace.PathComparer.Equals(row.PreviewPath, previewPath) ||
            row.AddedLines != entry.AddedLines ||
            row.RemovedLines != entry.RemovedLines || row.Lines.Count != entry.Lines.Count)
            return false;

        for (var i = 0; i < row.Lines.Count; i++)
        {
            var oldLine = row.Lines[i];
            var newLine = entry.Lines[i];
            if (oldLine.Number != newLine.LineNumber || oldLine.Marker != newLine.Marker || oldLine.Source != newLine.Content)
                return false;
        }
        return true;
    }
}
