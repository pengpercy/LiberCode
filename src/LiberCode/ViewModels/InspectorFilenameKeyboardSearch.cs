using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed class FilenameKeyboardSearch(long version, long visit, long viewEpoch, ProjectOption project,
        string root, string query, string? priorPath)
    {
        internal readonly long Version = version;
        internal readonly long Visit = visit;
        internal readonly long ViewEpoch = viewEpoch;
        internal readonly ProjectOption Project = project;
        internal readonly string Root = root;
        internal string Query = query;
        internal readonly string? PriorPath = priorPath;
        internal bool Loading = true;
        internal bool Opening;
        internal int Movement;
        internal int Index;
        internal IReadOnlyList<FileTreeNode> Rows = [];
    }

    private FilenameKeyboardSearch? _filenameKeyboard;
    private FileTreeNode? _filenameKeyboardActiveRow;
    public FileTreeNode? FilenameKeyboardActiveRow => _filenameKeyboardActiveRow;

    private bool OwnsFilenameKeyboard(FilenameKeyboardSearch search) =>
        ReferenceEquals(_filenameKeyboard, search) && _fileSearchOwner.IsCurrent(search.Version) &&
        OwnsFilenameKeyboardSurface(search);

    private bool OwnsFilenameKeyboardSurface(FilenameKeyboardSearch search) =>
        IsRightPanelOpen && IsFilesTab && IsFileTreeVisible && !IsFileContentSearchMode &&
        !IsOrchestrationClosing && !_hostLifetime.IsCancellationRequested &&
        search.Visit == ComposerDraftVisit && search.ViewEpoch == _fileTreeRevealViewEpoch &&
        ReferenceEquals(search.Project, CurrentProject) &&
        ProjectWorkspace.PathComparer.Equals(search.Root, InspectorWorkingDirectory);

    private void BeginFilenameKeyboardSearch(long version, string query, string root)
    {
        var priorPath = _filenameKeyboard is { Loading: false } previous && OwnsFilenameKeyboardSurface(previous)
            ? FilenameKeyboardActiveRow?.FullPath : null;
        RetireFilenameKeyboardSearch();
        if (string.IsNullOrWhiteSpace(query) || !Path.IsPathFullyQualified(root) || !IsRightPanelOpen || !IsFilesTab ||
            !IsFileTreeVisible || IsFileContentSearchMode || IsStaticPreview || IsImportedPreview || IsOrchestrationClosing ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project)
            return;
        _filenameKeyboard = new(version, ComposerDraftVisit, _fileTreeRevealViewEpoch, project, root, query, priorPath);
    }

    internal void RetireFilenameKeyboardSearch()
    {
        _filenameKeyboard = null;
        SetFilenameKeyboardActiveRow(null);
    }

    private void SetFilenameKeyboardActiveRow(FileTreeNode? row)
    {
        if (ReferenceEquals(row, _filenameKeyboardActiveRow)) return;
        if (_filenameKeyboardActiveRow is { } previous) previous.IsSearchKeyboardActive = false;
        _filenameKeyboardActiveRow = row;
        if (row is not null) row.IsSearchKeyboardActive = true;
        OnPropertyChanged(nameof(FilenameKeyboardActiveRow));
    }

    private void CompleteFilenameKeyboardSearch(long version, IReadOnlyList<FileTreeNode> visible, bool failed)
    {
        if (_filenameKeyboard is not { } search || search.Version != version || !OwnsFilenameKeyboard(search)) return;
        if (failed) { RetireFilenameKeyboardSearch(); return; }
        search.Rows = visible.Where(row => row.IsNameSearchResult && !row.IsDirectory && row.MayOpenFromFilenameSearch).ToArray();
        search.Loading = false;
        var start = 0;
        if (search.PriorPath is { } prior)
            for (var i = 0; i < search.Rows.Count; i++)
                if (ProjectWorkspace.PathComparer.Equals(search.Rows[i].FullPath, prior)) { start = i; break; }
        MoveFilenameKeyboardTo(search, start + search.Movement);
    }

    private void MoveFilenameKeyboardTo(FilenameKeyboardSearch search, int index)
    {
        search.Index = Math.Clamp(index, 0, Math.Max(0, search.Rows.Count - 1));
        SetFilenameKeyboardActiveRow(search.Rows.Count == 0 ? null : search.Rows[search.Index]);
    }

    internal string? CompleteCurrentScopedFilenameSearch(string query, Func<bool> ownsEditor)
    {
        if (_filenameKeyboard is not { Loading: false, Opening: false } search || !OwnsFilenameKeyboard(search) ||
            search.Project.IsArchived || search.Project.IsRemote ||
            search.Query != query || FileTreeSearchQuery != query || query != query.Trim() ||
            FileTreeSearchFailed || FileTreeSearchHasMoreMatches || search.Rows.Any(row => !VisibleFileTreeNodes.Contains(row)) ||
            !ownsEditor()) return null;
        return new ProjectFileNameSearch(query).CompleteScopedFilename(search.Rows.Select(row =>
            row.RelativePath.Replace(Path.DirectorySeparatorChar, '/')).ToArray());
    }

    internal bool TryNavigateFilenameSearch(string query, int direction, Func<bool> ownsEditor)
    {
        if (_filenameKeyboard is not { } search || !OwnsFilenameKeyboard(search) || search.Query != query)
            return false;
        if (direction != 0)
        {
            if (search.Opening) return true;
            if (search.Loading) search.Movement = Math.Clamp(search.Movement + direction, -80, 80);
            else MoveFilenameKeyboardTo(search, search.Index + direction);
            return true;
        }

        // Do not save Enter for a future result or dispatch it against an old row.
        if (search.Loading || search.Opening || FilenameKeyboardActiveRow is not { } target) return true;
        search.Opening = true;
        _ = OpenCurrentFilenameSearchRowAsync(search, target, ownsEditor);
        return true;
    }

    private async Task OpenCurrentFilenameSearchRowAsync(FilenameKeyboardSearch search, FileTreeNode row, Func<bool> ownsEditor)
    {
        bool Current() => ownsEditor() && OwnsFilenameKeyboard(search) && search.Query == FileTreeSearchQuery &&
            ReferenceEquals(row, FilenameKeyboardActiveRow) && VisibleFileTreeNodes.Contains(row) &&
            !IsOverlayOpen && !IsSettingsOpen && !IsModelPickerOpen;
        try
        {
            if (!Current()) return;
            // Filenames are metadata, not authorization to open a device, link,
            // or stale path. Reuse the existing bounded regular-file verification.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
            budget.CancelAfter(TimeSpan.FromSeconds(2));
            if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(
                    row.FullPath, search.Root, [search.Root], budget.Token) is null ||
                budget.IsCancellationRequested || !Current()) return;
            var file = CreateFileReference(row.FullPath);
            await OpenFileInRightPanelCoreAsync(file, Current);
            if (IsFileViewerVisible && ActiveInspectorFile is { } opened && opened.FullPath == file.FullPath &&
                search.Visit == ComposerDraftVisit && search.Query == FileTreeSearchQuery &&
                ReferenceEquals(search.Project, CurrentProject))
            {
                FileTreeSearchQuery = "";
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            // A stale or unavailable result cannot trigger any file-open action.
        }
        finally { search.Opening = false; }
    }
}
