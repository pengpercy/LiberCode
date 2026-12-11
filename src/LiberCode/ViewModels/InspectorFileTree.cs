using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class FileTreeNode : ObservableObject
{
    public string Name { get; }
    public string FullPath { get; }
    public string RelativePath { get; }
    public bool IsDirectory { get; }
    public int Depth { get; }
    public bool IsDimmed { get; }
    public string IconKey { get; }
    public string FileBadge { get; }
    public IBrush? AccentBrush { get; }

    public Thickness RowPadding => new(Depth * 16 + 8, 0, 8, 0);
    public double LabelOpacity => IsDimmed ? 0.48 : 1.0;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;

    internal bool ChildrenLoaded;
    internal List<FileTreeNode> Children { get; } = [];

    public FileTreeNode(string name, string fullPath, string relativePath, bool isDirectory, int depth, bool isDimmed)
    {
        Name = name;
        FullPath = fullPath;
        RelativePath = relativePath;
        IsDirectory = isDirectory;
        Depth = depth;
        IsDimmed = isDimmed;
        (IconKey, FileBadge, AccentBrush) = ResolveVisual(name, isDirectory);
    }

    private static (string IconKey, string Badge, IBrush? Brush) ResolveVisual(string name, bool isDirectory)
    {
        if (isDirectory) return ("ChevronIcon", "", null);
        var lower = name.ToLowerInvariant();
        if (lower is ".gitignore" or ".gitattributes" or ".gitmodules")
            return ("BranchIcon", "", SolidColorBrush.Parse("#E45B38"));
        var ext = Path.GetExtension(lower);
        return ext switch
        {
            ".md" or ".markdown" => ("FileIcon", "", SolidColorBrush.Parse("#16A34A")),
            ".json" or ".jsonc" or ".yaml" or ".yml" or ".toml" => ("CodeIcon", "", SolidColorBrush.Parse("#D97706")),
            ".cs" or ".fs" or ".ts" or ".tsx" or ".js" or ".jsx" or ".py" or ".go" or ".rs" or ".axaml" or ".xaml" or ".xml" or ".csproj" or ".sln" or ".props" or ".targets"
                => ("CodeIcon", "", SolidColorBrush.Parse("#0284C7")),
            ".sh" or ".zsh" or ".bash" or ".ps1" or ".cmd" or ".bat" => ("TerminalIcon", "", SolidColorBrush.Parse("#059669")),
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".svg" or ".ico" or ".bmp" => ("ImageFileIcon", "", SolidColorBrush.Parse("#9333EA")),
            _ => ("FileIcon", "", null)
        };
    }
}

public sealed partial class MainWindowViewModel
{
    private static readonly HashSet<string> DefaultDimmedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".idea", ".vs", ".vscode", ".DS_Store", "bin", "obj", "node_modules", "TestResults", "Thumbs.db", ".venv", "__pycache__"
    };

    private readonly List<FileTreeNode> _fileTreeRoots = [];
    private FileTreeNode? _selectedFileTreeNode;
    private string _fileTreeLoadedRoot = "";
    private HashSet<string> _gitignoreNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly FileTreeSearchDisplayOwner _fileSearchOwner = new();

    public ObservableCollection<FileTreeNode> VisibleFileTreeNodes { get; } = [];

    [ObservableProperty]
    private string _fileTreeSearchQuery = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFileTreeVisible), nameof(IsFileViewerVisible))]
    private bool _isViewingInspectorFile;

    partial void OnIsViewingInspectorFileChanged(bool value) => RefreshWorkspaceTextCreationScope();

    public bool IsFileTreeVisible => !IsViewingInspectorFile;
    public bool IsFileViewerVisible => IsViewingInspectorFile && ActiveInspectorFile is not null;

    partial void OnFileTreeSearchQueryChanged(string value)
    {
        var version = _fileSearchOwner.Advance();
        if (string.IsNullOrWhiteSpace(value))
        {
            RebuildVisibleFileTree();
            return;
        }

        var query = new ProjectFileNameSearch(value);
        var root = InspectorWorkingDirectory;
        if (IsStaticPreview)
        {
            VisibleFileTreeNodes.Clear();
            foreach (var file in InspectorFiles.Where(f =>
                query.Matches(f.FileName) || query.Matches(f.FullPath)))
            {
                VisibleFileTreeNodes.Add(new FileTreeNode(file.FileName, file.FullPath, file.FullPath, false, 0, false));
            }
            return;
        }

        if (!Directory.Exists(root)) return;
        _ = Task.Run(() => SearchWorkspaceFilesAsync(root, query, version));
    }

    private void EnsureFileTreeLoaded(bool forceRefresh = false)
    {
        if (IsStaticPreview)
        {
            if (!forceRefresh && _fileTreeRoots.Count > 0) return;
            _fileTreeRoots.Clear();
            foreach (var file in InspectorFiles)
                _fileTreeRoots.Add(new FileTreeNode(file.FileName, file.FullPath, file.FileName, false, 0, false));
            RebuildVisibleFileTree();
            return;
        }

        var root = InspectorWorkingDirectory;
        if (!forceRefresh && string.Equals(_fileTreeLoadedRoot, root, StringComparison.Ordinal) && _fileTreeRoots.Count > 0)
            return;

        _fileTreeLoadedRoot = root;
        _fileTreeRoots.Clear();
        _gitignoreNames = LoadTopLevelGitignoreNames(root);

        if (Directory.Exists(root))
        {
            foreach (var node in EnumerateDirectoryNodes(root, root, depth: 0))
                _fileTreeRoots.Add(node);
        }

        if (string.IsNullOrWhiteSpace(FileTreeSearchQuery))
            RebuildVisibleFileTree();
        else
            OnFileTreeSearchQueryChanged(FileTreeSearchQuery);
    }

    private List<FileTreeNode> EnumerateDirectoryNodes(string root, string directory, int depth)
    {
        var nodes = new List<FileTreeNode>();
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var name = Path.GetFileName(entry);
                if (string.IsNullOrEmpty(name) || name == ".git") continue;
                var isDir = Directory.Exists(entry);
                var rel = Path.GetRelativePath(root, entry);
                var dimmed = DefaultDimmedNames.Contains(name) || _gitignoreNames.Contains(name);
                var node = new FileTreeNode(name, entry, rel, isDir, depth, dimmed);
                nodes.Add(node);
            }
        }
        catch { /* Ignore inaccessible directories */ }

        nodes.Sort((a, b) => FileTreeDisplayOrder.Compare(a.Name, a.IsDirectory, b.Name, b.IsDirectory));
        return nodes;
    }

    private static HashSet<string> LoadTopLevelGitignoreNames(string root)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var gitignore = Path.Combine(root, ".gitignore");
            if (!File.Exists(gitignore)) return set;
            foreach (var raw in File.ReadLines(gitignore))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('!')) continue;
                line = line.TrimStart('/').TrimEnd('/');
                if (!line.Contains('/') && !line.Contains('*') && !line.Contains('?'))
                    set.Add(line);
            }
        }
        catch { }
        return set;
    }

    private void RebuildVisibleFileTree()
    {
        VisibleFileTreeNodes.Clear();
        AppendNodes(_fileTreeRoots);
    }

    private void AppendNodes(List<FileTreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            VisibleFileTreeNodes.Add(node);
            if (node.IsDirectory && node.IsExpanded)
                AppendNodes(node.Children);
        }
    }

    private async Task SearchWorkspaceFilesAsync(string root, ProjectFileNameSearch query, long version)
    {
        var results = new List<FileTreeNode>(64);
        var pending = new Queue<string>();
        pending.Enqueue(root);

        while (pending.Count > 0 && results.Count < 80)
        {
            if (!_fileSearchOwner.IsCurrent(version)) return;
            var dir = pending.Dequeue();
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(dir); }
            catch { continue; }

            foreach (var entry in entries)
            {
                if (!_fileSearchOwner.IsCurrent(version)) return;
                var name = Path.GetFileName(entry);
                if (string.IsNullOrEmpty(name)) continue;
                var isDir = Directory.Exists(entry);
                if (isDir)
                {
                    if (DefaultDimmedNames.Contains(name)) continue;
                    pending.Enqueue(entry);
                }
                else
                {
                    var rel = Path.GetRelativePath(root, entry);
                    if (query.Matches(rel))
                    {
                        results.Add(new FileTreeNode(rel, entry, rel, false, 0, false));
                        if (results.Count >= 80) break;
                    }
                }
            }
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!_fileSearchOwner.IsCurrent(version) ||
                !string.Equals(root, InspectorWorkingDirectory, StringComparison.Ordinal)) return;
            VisibleFileTreeNodes.Clear();
            foreach (var item in results)
                VisibleFileTreeNodes.Add(item);
        });
    }

    public void SelectFileTreeNode(FileTreeNode? node)
    {
        if (_selectedFileTreeNode is not null)
            _selectedFileTreeNode.IsSelected = false;
        _selectedFileTreeNode = node;
        if (_selectedFileTreeNode is not null)
            _selectedFileTreeNode.IsSelected = true;
    }

    [RelayCommand]
    private async Task ActivateFileTreeNodeAsync(FileTreeNode? node)
    {
        if (node is null) return;
        SelectFileTreeNode(node);
        if (node.IsDirectory)
        {
            node.IsExpanded = !node.IsExpanded;
            if (node.IsExpanded && !node.ChildrenLoaded)
            {
                node.ChildrenLoaded = true;
                node.Children.Clear();
                node.Children.AddRange(EnumerateDirectoryNodes(InspectorWorkingDirectory, node.FullPath, node.Depth + 1));
            }
            RebuildVisibleFileTree();
            return;
        }

        var file = CreateFileReference(node.FullPath);
        await OpenFileInRightPanelAsync(file);
    }

    [RelayCommand]
    private void RefreshFileTree()
    {
        EnsureFileTreeLoaded(forceRefresh: true);
    }

    [RelayCommand]
    private void CollapseAllFileTreeFolders()
    {
        static void Collapse(List<FileTreeNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (!node.IsDirectory) continue;
                node.IsExpanded = false;
                Collapse(node.Children);
            }
        }
        Collapse(_fileTreeRoots);
        if (string.IsNullOrWhiteSpace(FileTreeSearchQuery))
            RebuildVisibleFileTree();
    }

    [RelayCommand]
    private async Task BackToInspectorFileTreeAsync()
    {
        var request = ++_inspectorOpenFileRequest;
        var file = ActiveInspectorFile;
        var key = CaptureInspectorEditKey();
        if (file is not null && !await FlushInspectorTextBeforeCloseAsync(file)) return;
        if (request != _inspectorOpenFileRequest || file != ActiveInspectorFile ||
            key != CaptureInspectorEditKey() || !IsRightPanelOpen || !IsFilesTab)
            return;
        if (IsInspectorTextEditing) ResetInspectorTextEdit(keepDraft: true);
        ShowFileTree();
    }

    [RelayCommand]
    private void ShowFileTree()
    {
        IsViewingInspectorFile = false;
        EnsureFileTreeLoaded();
    }

    private static InlineFileReference CreateFileReference(string fullPath)
    {
        var name = Path.GetFileName(fullPath);
        var ext = Path.GetExtension(fullPath).TrimStart('.').ToUpperInvariant();
        string sizeLabel = "";
        try
        {
            if (File.Exists(fullPath))
                sizeLabel = $"{new FileInfo(fullPath).Length:N0} B";
        }
        catch { }
        return new InlineFileReference(name, fullPath, null, sizeLabel, ext);
    }
}
