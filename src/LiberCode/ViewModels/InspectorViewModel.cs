using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Terminal;

namespace LiberCode.ViewModels;

public sealed record InspectorFolder(string Path, IReadOnlyList<InlineFileReference> Files);

public sealed partial class TerminalTab : ObservableObject, IDisposable
{
    private readonly TerminalSession? _session;
    private readonly List<string> _lines = [];

    public string Id { get; }
    public string Title { get; }

    [ObservableProperty]
    private string _output;

    public TerminalTab(string id, string title, string initialOutput, string? workingDirectory = null)
    {
        Id = id;
        Title = title;
        _output = initialOutput;
        if (!string.IsNullOrWhiteSpace(initialOutput))
            _lines.Add(initialOutput);

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            try
            {
                _session = new TerminalSession(id, workingDirectory);
                _session.OutputReceived += line =>
                {
                    Dispatcher.UIThread.Post(() => AppendLine(line));
                };
            }
            catch
            {
                // Fallback to static output if shell spawn fails in headless test
            }
        }
    }

    public async Task RunCommandAsync(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return;
        AppendLine($"› {command}");
        if (_session is not null)
            await _session.WriteCommandAsync(command);
    }

    private void AppendLine(string line)
    {
        _lines.Add(line);
        if (_lines.Count > 300)
            _lines.RemoveRange(0, _lines.Count - 300);
        Output = string.Join('\n', _lines);
    }

    public void Dispose() => _session?.Dispose();
}

public sealed partial class MainWindowViewModel
{
    private int _nextTerminal = 1;
    private readonly GitWorkspaceService _gitWorkspace = new();
    private IReadOnlyList<DiffLine> _liveDiffLines = [];

    [ObservableProperty]
    private string _terminalCommandInput = "";

    public IReadOnlyList<InlineFileReference> InspectorFiles => ActiveTurns.SelectMany(turn => turn.Record.ReferencedFiles)
        .DistinctBy(file => file.FullPath).ToArray();
    public IReadOnlyList<InspectorFolder> InspectorFolders => InspectorFiles
        .GroupBy(file => Path.GetDirectoryName(file.FullPath) ?? "")
        .Select(group => new InspectorFolder(FolderLabel(group.Key), group.ToArray())).ToArray();
    private static string FolderLabel(string path) => path.Length == 0 ? "工作区" :
        path.StartsWith(DemoConversation.Root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? Path.GetRelativePath(DemoConversation.Root, path) : path;

    public ObservableCollection<TerminalTab> Terminals { get; } = [];
    public ObservableCollection<string> SideReplies { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowThreadHeaderDetails))]
    private bool _isRightPanelOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowThreadHeaderDetails))]
    private bool _isRightPanelMaximized;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInspectorGuide), nameof(IsDiffTab), nameof(IsFilesTab),
        nameof(IsPreviewTab), nameof(IsSideThreadTab))]
    private string _activeRightPanelTab = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InspectorFileText), nameof(InspectorDiffLines))]
    private InlineFileReference? _activeInspectorFile;

    [ObservableProperty]
    private bool _isTerminalOpen;

    [ObservableProperty]
    private TerminalTab? _activeTerminal;

    [ObservableProperty]
    private string _sideReply = "";

    [ObservableProperty]
    private string _previewAddress = "http://localhost:5173/history";

    [ObservableProperty]
    private string _displayedPreviewAddress = "http://localhost:5173/history";

    [ObservableProperty]
    private string _detailsEditor = "VS Code";

    [ObservableProperty]
    private string _projectScript = "";

    [ObservableProperty]
    private bool _isScriptEditorOpen;

    public bool ShowThreadHeaderDetails => IsRightPanelOpen && !IsRightPanelMaximized;
    public bool IsInspectorGuide => ActiveRightPanelTab.Length == 0;
    public bool IsDiffTab => ActiveRightPanelTab == "Diff";
    public bool IsFilesTab => ActiveRightPanelTab == "Files";
    public bool IsPreviewTab => ActiveRightPanelTab == "Preview";
    public bool IsSideThreadTab => ActiveRightPanelTab == "Side Thread";

    public IReadOnlyList<DiffLine> InspectorDiffLines => _liveDiffLines.Count > 0
        ? _liveDiffLines
        : ActiveInspectorFile?.FileName switch
        {
            "SessionHistoryStore.cs" =>
            [
                new("40", " ", "await using var tx = connection.BeginTransaction();"),
                new("41", "-", "await SaveEntryAsync(entry, ct);"),
                new("41", "+", "await SaveEntryAsync(entry, tx, ct);"),
                new("42", "+", "await tx.CommitAsync(ct);"),
                new("43", " ", "return entry.Id;")
            ],
            "SessionHistoryStoreTests.cs" =>
            [
                new("38", " ", "[Fact]"),
                new("39", "+", "public async Task CancelledWritePreservesPriorSnapshot()"),
                new("40", "+", "{"),
                new("41", "+", "    await AssertPriorEntryRemainsVisibleAsync();"),
                new("42", "+", "}")
            ],
            _ => []
        };

    partial void OnActiveInspectorFileChanged(InlineFileReference? value)
    {
        _liveDiffLines = [];
        if (value is { FullPath.Length: > 0 } && File.Exists(value.FullPath))
            _ = LoadLiveDiffAsync(value.FullPath);
    }

    private async Task LoadLiveDiffAsync(string fullPath)
    {
        var dir = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(dir)) return;
        try
        {
            var raw = await _gitWorkspace.GetUnifiedDiffAsync(dir, Path.GetFileName(fullPath));
            var parsed = UnifiedDiffParser.Parse(raw)
                .Select(d => new DiffLine(d.LineNumber, d.Prefix, d.Content))
                .ToArray();
            if (parsed.Length > 0)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    _liveDiffLines = parsed;
                    OnPropertyChanged(nameof(InspectorDiffLines));
                });
            }
        }
        catch { }
    }

    public string InspectorFileText
    {
        get
        {
            if (ActiveInspectorFile is { FullPath.Length: > 0 } file && File.Exists(file.FullPath))
            {
                try
                {
                    var lines = File.ReadLines(file.FullPath).Take(200).ToArray();
                    return string.Join('\n', lines.Select((line, idx) => $"{idx + 1,4}  {line}"));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            return ActiveInspectorFile?.FileName switch
            {
                "SessionHistoryStore.cs" => "40  await using var tx = connection.BeginTransaction();\n41  await SaveEntryAsync(entry, tx, ct);\n42  await tx.CommitAsync(ct);\n43  return entry.Id;",
                "SessionHistoryStoreTests.cs" => "38  [Fact]\n39  public async Task CancelledWritePreservesPriorSnapshot()\n40  {\n41      await AssertPriorEntryRemainsVisibleAsync();\n42  }",
                _ => ""
            };
        }
    }

    [RelayCommand]
    private void ToggleRightPanel()
    {
        IsRightPanelOpen = !IsRightPanelOpen;
        if (!IsRightPanelOpen)
            IsRightPanelMaximized = false;
    }

    [RelayCommand]
    private void ToggleRightPanelMaximized()
    {
        if (IsRightPanelOpen)
            IsRightPanelMaximized = !IsRightPanelMaximized;
    }

    [RelayCommand]
    private void SelectInspectorTab(string tab)
    {
        ActiveRightPanelTab = tab;
        IsRightPanelOpen = true;
        if (tab is "Diff" or "Files")
            ActiveInspectorFile ??= InspectorFiles.FirstOrDefault();
    }

    [RelayCommand]
    private void OpenFileInRightPanel(InlineFileReference file)
    {
        ActiveInspectorFile = file;
        SelectInspectorTab("Files");
    }

    [RelayCommand]
    private void OpenDiffInRightPanel(InlineFileReference file)
    {
        ActiveInspectorFile = file;
        SelectInspectorTab("Diff");
    }

    [RelayCommand]
    private void ToggleTerminal()
    {
        IsTerminalOpen = !IsTerminalOpen;
        if (IsTerminalOpen && Terminals.Count == 0)
            AddTerminal();
    }

    [RelayCommand]
    private void AddTerminal()
    {
        var number = _nextTerminal++;
        var cwd = Environment.CurrentDirectory;
        var initial = $"LiberCode Shell · {cwd}";
        var terminal = new TerminalTab($"terminal-{number}", $"Terminal {number}", initial, cwd);
        Terminals.Add(terminal);
        ActiveTerminal = terminal;
        IsTerminalOpen = true;
    }

    [RelayCommand]
    private async Task ExecuteTerminalCommand()
    {
        var cmd = TerminalCommandInput.Trim();
        if (cmd.Length == 0) return;
        if (ActiveTerminal is null)
            AddTerminal();
        TerminalCommandInput = "";
        if (ActiveTerminal is not null)
            await ActiveTerminal.RunCommandAsync(cmd);
    }

    [RelayCommand]
    private void SelectTerminal(TerminalTab terminal) => ActiveTerminal = terminal;

    [RelayCommand]
    private void CloseTerminal()
    {
        if (ActiveTerminal is null)
            return;
        var closing = ActiveTerminal;
        var index = Terminals.IndexOf(closing);
        Terminals.Remove(closing);
        closing.Dispose();
        ActiveTerminal = Terminals.Count == 0 ? null : Terminals[Math.Clamp(index - 1, 0, Terminals.Count - 1)];
        if (Terminals.Count == 0)
            IsTerminalOpen = false;
    }

    [RelayCommand]
    private void SendSideReply()
    {
        if (!string.IsNullOrWhiteSpace(SideReply))
        {
            SideReplies.Add(SideReply.Trim());
            SideReply = "";
        }
    }

    [RelayCommand]
    private void RefreshPreview() => DisplayedPreviewAddress = PreviewAddress.Trim();

    [RelayCommand]
    private void SaveProjectScript() => IsScriptEditorOpen = false;

    private void RefreshInspector(bool switchedThread)
    {
        if (switchedThread)
        {
            ActiveInspectorFile = null;
            SideReplies.Clear();
        }
        OnPropertyChanged(nameof(InspectorFiles));
        OnPropertyChanged(nameof(InspectorFolders));
        if (IsFilesTab || IsDiffTab)
            ActiveInspectorFile ??= InspectorFiles.FirstOrDefault();
    }
}

public sealed record DiffLine(string Number, string Marker, string Source)
{
    public bool IsAddition => Marker == "+";
    public bool IsRemoval => Marker == "-";
}
