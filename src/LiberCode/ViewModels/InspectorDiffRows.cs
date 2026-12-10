using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly record struct DiffDisclosureScope(string? Conversation, string Directory, string CompareRef);
    private readonly record struct DiffDisclosureKey(DiffDisclosureScope Scope, string Path);

    private DiffDisclosureScope? _diffProjectionScope;
    private readonly Dictionary<DiffDisclosureKey, bool> _diffDisclosures = new();

    [RelayCommand]
    private async Task OpenDiffFilePreviewAsync(DiffFileGroupViewModel? row)
    {
        if (row is null || !row.OffersFilePreview || _diffProjectionScope is not { } scope) return;
        var request = _diffRowsRequest;
        bool StillCurrent() => DiffEntryStillCurrent() && request == _diffRowsRequest &&
            _diffProjectionScope == scope && ComposerContextId == scope.Conversation &&
            ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, scope.Directory) &&
            InspectorDiffFiles.Contains(row);
        if (!StillCurrent()) return;

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var root = row.PathIsWorkingDirectoryRelative ? scope.Directory :
                await _gitWorkspace.GetRepositoryRootAsync(scope.Directory, timeout.Token);
            if (!StillCurrent()) return;

            // Git patch headers are repo-relative, but untracked names come from the active directory.
            // The base only resolves the name; it must not widen the inspector's allowed scope.
            if (root is not null &&
                WorkspaceFilePreviewRoute.Resolve(row.RelativePath, root, [scope.Directory]) is
                    { Kind: WorkspaceFilePreviewKind.File, Path: { } full } &&
                await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(full, scope.Directory, [scope.Directory], timeout.Token)
                    is not null)
            {
                if (StillCurrent())
                    OpenFileInRightPanel(new InlineFileReference(Path.GetFileName(full), full, null, "", ""));
                return;
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            // A stale or inaccessible preview is never routed to the external editor.
        }

        if (StillCurrent()) ShowInspectorFeedback(UiText.T("无法读取当前项目文件"));
    }

    private void SetDiffFileExpanded(DiffFileGroupViewModel row, bool expanded)
    {
        row.IsExpanded = expanded;
        if (_diffProjectionScope is not { Conversation: { } conversation } scope ||
            !string.Equals(conversation, ComposerContextId, StringComparison.Ordinal)) return;

        // Window-only, just explicit choices; cache the exact path even while it is absent.
        var key = new DiffDisclosureKey(scope, row.RelativePath);
        const int capacity = 512;
        if (_diffDisclosures.Count == capacity && !_diffDisclosures.ContainsKey(key))
            _diffDisclosures.Remove(_diffDisclosures.Keys.First());
        _diffDisclosures[key] = expanded;
    }

    // Reconcile only the loaded, finite snapshot. Do not reuse a view model from
    // another conversation/checkout/ref, even if it shows the same relative path.
    private void ApplyInspectorDiffRows(string directory, string compareRef, IReadOnlyList<GitFileDiffEntry> entries)
    {
        var scope = new DiffDisclosureScope(ComposerContextId, directory, compareRef);
        if (_diffProjectionScope != scope)
        {
            _diffProjectionScope = scope;
            InspectorDiffFiles.Clear();
        }

        var existing = InspectorDiffFiles
            .GroupBy(row => row.RelativePath, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => new Queue<DiffFileGroupViewModel>(group), StringComparer.Ordinal);
        var firstSnapshot = InspectorDiffFiles.Count == 0;
        var desired = new DiffFileGroupViewModel[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var previous = existing.TryGetValue(entry.RelativePath, out var matching) && matching.TryDequeue(out var row)
                ? row
                : null;
            var expanded = previous?.IsExpanded ??
                (_diffDisclosures.TryGetValue(new(scope, entry.RelativePath), out var remembered)
                    ? remembered : firstSnapshot && i == 0);
            desired[i] = previous is not null && Matches(previous, entry)
                ? previous
                : new DiffFileGroupViewModel(entry, expanded);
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

    private static bool Matches(DiffFileGroupViewModel row, GitFileDiffEntry entry)
    {
        if (row.Status != entry.Status || row.PathIsWorkingDirectoryRelative != entry.PathIsWorkingDirectoryRelative ||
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
