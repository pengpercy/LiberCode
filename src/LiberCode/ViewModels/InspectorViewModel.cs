using LiberCode.Providers;
using LiberCode.Core.Projects;
using Avalonia.Media.Imaging;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Preview;
using LiberCode.Core.Terminal;

namespace LiberCode.ViewModels;

public sealed record InspectorFolder(string Path, IReadOnlyList<InlineFileReference> Files);

public sealed partial class TerminalTab : ObservableObject, IDisposable
{
    private readonly Task<TerminalSession>? _session;
    private readonly bool _isLocalLinuxPty;
    private volatile bool _disposed;

    [ObservableProperty]
    private bool _isSelected;
    private readonly TerminalOutputBuffer _transcript = new();

    public string Id { get; }
    public string Title { get; }
    public string? WorkingDirectory { get; }
    public string? RemoteHost { get; }

    public string? TransportDescription => string.IsNullOrWhiteSpace(WorkingDirectory)
        ? UiText.T("静态终端预览")
        : _isLocalLinuxPty ? UiText.T("此终端使用本机 Linux PTY。不支持完整屏幕渲染或调整终端尺寸。")
        : TerminalSession.Transport switch
        {
            TerminalTransport.RedirectedStandardStreams when RemoteHost is not null =>
                UiText.T("SSH 的本地进程使用重定向输入和输出。此面板不提供本地 PTY 或 ConPTY。"),
            TerminalTransport.RedirectedStandardStreams =>
                UiText.T("此终端使用重定向输入和输出，不提供 PTY 或 ConPTY。需要完整终端界面的程序可能无法正常运行。"),
            _ => null
        };

    [ObservableProperty]
    private string _output;

    public TerminalTab(string id, string title, string initialOutput, string? workingDirectory = null, string? remoteHost = null)
        : this(id, title, initialOutput, workingDirectory, remoteHost, localPty: null) { }

    internal TerminalTab(string id, string title, string initialOutput, LocalLinuxPtyLaunchPlan localPty)
        : this(id, title, initialOutput, localPty.WorkingDirectory, remoteHost: null, localPty) { }

    private TerminalTab(string id, string title, string initialOutput, string? workingDirectory, string? remoteHost,
        LocalLinuxPtyLaunchPlan? localPty)
    {
        Id = id;
        Title = title;
        WorkingDirectory = workingDirectory;
        RemoteHost = remoteHost;
        _isLocalLinuxPty = localPty is not null;
        if (!string.IsNullOrWhiteSpace(initialOutput))
            _transcript.Append(initialOutput);
        _output = _transcript.ReadForPublication();

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            _session = Task.Run(() =>
            {
                if (localPty is not null) return TerminalSession.StartLocalLinuxPty(id, localPty, AppendLine);
                return new TerminalSession(id, workingDirectory, remoteHost is null ? null :
                    ProviderSetup.StartSshProjectShell(remoteHost, workingDirectory),
                    AppendLine);
            });
            _ = ReportLifecycleAsync(_session);
        }
    }

    private async Task ReportLifecycleAsync(Task<TerminalSession> startup)
    {
        TerminalSession session;
        try { session = await startup; }
        catch (Exception)
        {
            AppendLine(UiText.T("终端未能启动。请检查 shell、工作目录或 SSH 配置。"));
            return;
        }

        try
        {
            if (await session.Completion is { } exitCode)
                AppendLine(string.Format(
                    System.Globalization.CultureInfo.CurrentCulture, UiText.T("终端已退出（退出码 {0}）。"), exitCode));
        }
        catch (Exception)
        {
            AppendLine(UiText.T("无法确认终端的退出状态。"));
        }
    }

    public async Task RunCommandAsync(string command)
    {
        if (string.IsNullOrWhiteSpace(command) || _disposed) return;
        if (_session is null)
        {
            AppendLine($"› {command}");
            AppendLine(UiText.T("静态终端预览"));
            return;
        }

        TerminalSession session;
        try { session = await _session; }
        catch (Exception) { return; } // The lifecycle observer reports launch failures once.
        if (_disposed) return;

        AppendLine($"› {command}");
        try { await Task.Run(() => session.WriteCommandAsync(command)); }
        catch (Exception error)
        {
            AppendLine(error.Message);
        }
    }

    private void AppendLine(string line)
    {
        if (_disposed) return;
        if (_transcript.Append(line))
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed) Output = _transcript.ReadForPublication();
            });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_session is { } startup)
            _ = Task.Run(async () =>
            {
                try { (await startup).Dispose(); }
                catch { /* Startup failures are reported by the lifecycle observer. */ }
            });
    }
}

public sealed partial class MainWindowViewModel
{
    private int _nextTerminal = 1;
    private readonly GitWorkspaceService _gitWorkspace = new();
    private IReadOnlyList<DiffLine> _liveDiffLines = [];

    [ObservableProperty]
    private string _terminalCommandInput = "";

    public IReadOnlyList<InlineFileReference> InspectorFiles => !IsStaticPreview ? _liveFiles :
        (ActiveThread?.Turns.Take(_historyStart) ?? []).Concat(ActiveTurns.Select(turn => turn.Record))
        .SelectMany(turn => turn.ReferencedFiles).DistinctBy(file => file.FullPath).ToArray();
    public IReadOnlyList<InspectorFolder> InspectorFolders => InspectorFiles
        .GroupBy(file => Path.GetDirectoryName(file.FullPath) ?? "")
        .Select(group => new InspectorFolder(IsStaticPreview ? FolderLabel(group.Key) : Path.GetRelativePath(InspectorWorkingDirectory, group.Key), group.ToArray())).ToArray();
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
        nameof(IsPreviewTab), nameof(IsSideThreadTab), nameof(IsInspectorTerminal), nameof(IsPullRequestTab), nameof(IsLinkedItemsTab), nameof(IsDevicesTab))]
    private string _activeRightPanelTab = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InspectorFileText), nameof(InspectorDiffLines), nameof(InspectorFileLines), nameof(HasMediaPreview))]
    private InlineFileReference? _activeInspectorFile;

    [ObservableProperty]
    private bool _isTerminalOpen;

    [ObservableProperty]
    private TerminalTab? _activeTerminal;

    [ObservableProperty]
    private string _sideReply = "";

    [ObservableProperty]
    private string _previewAddress = "";

    [ObservableProperty]
    private string _displayedPreviewAddress = "";
    private (string Id, string Location, string Host, string Checkout)? _previewProject;
    private bool _previewScopeInitialized;
    private bool _resettingPreviewScope;
    private readonly PreviewAddressSession _previewAddressSession = new();

    public PreviewAddressSession.RestoreRequest? PreviewAddressRecovery => _previewAddressSession.Recovery;
    public bool CanRestorePreviewAddress => PreviewAddressRecovery is not null;
    public string PreviewAddressStatus => UiText.T(_previewAddressSession.IsDirty
        ? "地址已修改，点击刷新进行校验。"
        : _previewAddressSession.Error switch
        {
            PreviewAddressError.Empty => "请输入预览地址。",
            PreviewAddressError.Malformed => "预览地址格式无效。",
            PreviewAddressError.UnsupportedScheme => "请输入完整的 HTTP/HTTPS 地址或本机地址（如 localhost:5173）。",
            PreviewAddressError.Credentials => "预览地址不能包含账号或密码。",
            PreviewAddressError.NetworkFile => "不支持网络文件预览地址。",
            _ => "仅显示地址；当前视图不会加载网页。"
        }) + RetainedPreviewAddressStatus();

    private string RetainedPreviewAddressStatus()
    {
        if (DisplayedPreviewAddress.Length == 0) return "";
        if (_previewAddressSession.IsDirty || _previewAddressSession.Error == PreviewAddressError.None)
            return "\n" + DisplayedPreviewAddress;
        return "\n" + string.Format(System.Globalization.CultureInfo.CurrentCulture,
            UiText.T("保留上次有效地址：{0}"), DisplayedPreviewAddress);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsEditorLabel))]
    private string _detailsEditor = "VS Code";
    public string DetailsEditorLabel => string.Format(UiText.T("在 {0} 中打开"), DetailsEditor);

    public bool ShowThreadHeaderDetails => IsRightPanelOpen && !IsRightPanelMaximized;
    public bool IsInspectorGuide => ActiveRightPanelTab.Length == 0;
    public bool IsDiffTab => ActiveRightPanelTab == "Diff";
    public bool IsFilesTab => ActiveRightPanelTab == "Files";
    public bool IsPreviewTab => ActiveRightPanelTab == "Preview";
    public bool IsSideThreadTab => ActiveRightPanelTab == "Side Thread";

    public IReadOnlyList<DiffLine> InspectorDiffLines => !IsStaticPreview
        ? _liveDiffLines
        : ActiveInspectorFile?.FileName switch
        {
            "ProviderModelPicker.axaml" =>
            [
                new("40", " ", "<StackPanel>"),
                new("41", "-", "  <TextBox />"),
                new("41", "+", "  <TextBox Name=\"ModelSearchField\" />"),
                new("42", "+", "  <ItemsControl ItemsSource=\"{Binding PickerModels}\" />"),
                new("43", " ", "</StackPanel>")
            ],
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

    private IReadOnlyList<InlineFileReference> _liveFiles = [];
    private string _liveFileText = "";
    private int _workspaceRequest;
    private int _fileRequest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMediaPreview))]
    private Bitmap? _inspectorImage;

    [ObservableProperty]
    private string _inspectorWorkspaceStatus = "";

    private string InspectorWorkingDirectory => ComposerDirectory(ActiveThread);

    private async Task LoadWorkspaceInspectorAsync(string root, string surface, int request, ProjectConfiguration? settings, ManagedProjectWorktree? workspace)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var paths = workspace is null ? await ProjectWorkspace.ListFilesAsync(root, settings, timeout.Token)
                : await ProjectWorkspace.ListManagedFilesAsync(workspace, timeout.Token);
            var files = paths.Select(path => new FileInfo(Path.Combine(root, path)))
                .Where(file => file.Exists)
                .Select(file => new InlineFileReference(file.Name, file.FullName, null,
                    $"{file.Length:N0} B", file.Extension.TrimStart('.').ToUpperInvariant()))
                .ToArray();

            DiffLine[] lines = [];
            if (surface == "Diff")
            {
                var repositories = workspace?.Checkouts.Select(checkout => checkout.Path).Distinct().ToArray() ?? [root];
                var diffs = new List<DiffLine>();
                foreach (var repository in repositories.Where(Directory.Exists))
                {
                    var raw = await _gitWorkspace.GetUnifiedDiffAsync(repository, ct: timeout.Token);
                    var change = UnifiedDiffParser.Parse(raw, 400 - diffs.Count);
                    if (change.Count == 0) continue;
                    if (repositories.Length > 1) diffs.Add(new("", "", Path.GetRelativePath(root, repository)));
                    diffs.AddRange(change.Take(400 - diffs.Count)
                        .Select(line => new DiffLine(line.LineNumber, line.Prefix, line.Kind switch
                        {
                            ParsedDiffLineKind.Rename => UiText.T("重命名") + "： " + line.PreviousPath + " → " + line.Content +
                                (line.PreviousMode is not null && line.CurrentMode is not null
                                    ? " · " + UiText.T("文件模式已更改") + $" ({line.PreviousMode} → {line.CurrentMode})" : ""),
                            ParsedDiffLineKind.Binary => UiText.T("二进制文件（无文本差异）") +
                                (line.PreviousPath is { } priorPath ? " · " + priorPath + " → " + line.Content :
                                    line.Content.Length == 0 ? "" : " · " + line.Content),
                            ParsedDiffLineKind.BinaryAddition => UiText.T("新增二进制文件（无文本差异）") + " · " + line.Content,
                            ParsedDiffLineKind.BinaryRemoval => UiText.T("删除二进制文件（无文本差异）") + " · " + line.Content,
                            ParsedDiffLineKind.EmptyAddition => UiText.T("新增空文件") + " · " + line.Content,
                            ParsedDiffLineKind.EmptyRemoval => UiText.T("删除空文件") + " · " + line.Content,
                            ParsedDiffLineKind.ModeChange => UiText.T("文件模式已更改") + " · " + line.Content +
                                $" ({line.PreviousMode} → {line.CurrentMode})",
                            _ => line.Content
                        })));
                    if (diffs.Count >= 400) break;
                }
                lines = diffs.ToArray();
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (request != _workspaceRequest) return;
                _liveFiles = files;
                _liveDiffLines = lines;
                OnPropertyChanged(nameof(InspectorFiles));
                OnPropertyChanged(nameof(InspectorFolders));
                OnPropertyChanged(nameof(InspectorDiffLines));
                InspectorWorkspaceStatus = surface == "Diff"
                    ? lines.Length == 0 ? "没有可显示的 Git 差异。" : ""
                    : files.Length == 0 ? "工作区没有可显示的文件。" : "";
                if (surface == "Files")
                    ActiveInspectorFile ??= InspectorFiles.FirstOrDefault();
            });
        }
        catch (Exception error)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (request == _workspaceRequest)
                    InspectorWorkspaceStatus = error.Message;
            });
        }
    }

    partial void OnActiveInspectorFileChanged(InlineFileReference? value)
    {
        if (IsStaticPreview) return;
        var request = ++_fileRequest;
        _liveFileText = "";
        var previous = InspectorImage;
        InspectorImage = null;
        previous?.Dispose();
        if (value is not null)
        {
            var root = InspectorWorkingDirectory;
            string[] imageRoots = CurrentProject is { IsRemote: false } ? [root,
                .. (LocalCheckoutSettings(root)?.Folders ?? []).Select(folder => ProjectWorkspace.ResolveFolder(root, folder.Path)).OfType<string>()] : [];
            _ = Task.Run(() => LoadInspectorFileAsync(root, value.FullPath, request, imageRoots));
        }
    }

    private async Task LoadInspectorFileAsync(string root, string path, int request, string[] imageRoots)
    {
        Bitmap? image = null;
        string text = "";
        try
        {
            var full = Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : Path.GetFullPath(path, root);
            if (LocalMediaPreviewSource.IsRasterCandidate(path))
            {
                var snapshot = await LocalMediaPreviewSource.ReadAsync(full, imageRoots);
                if (snapshot.Bytes is { } bytes)
                {
                    using var content = new MemoryStream(bytes, writable: false);
                    image = ComposerAttachment.DecodePreview(content, 1024);
                }
                else
                    text = UiText.T(snapshot.Error switch
                    {
                        LocalMediaPreviewError.Missing => "图像文件不存在，无法预览。",
                        LocalMediaPreviewError.TooLarge => "图像超过 10 MB，无法预览。",
                        LocalMediaPreviewError.Disallowed => "不允许预览此图像文件。",
                        LocalMediaPreviewError.UnsupportedType or LocalMediaPreviewError.TypeMismatch =>
                            "不支持此图像格式，或图像内容与文件名不符。",
                        _ => "无法读取图像预览。"
                    });
            }
            else
            {
                using var reader = new StreamReader(full);
                var buffer = new char[64 * 1024 + 1];
                var length = await reader.ReadBlockAsync(buffer.AsMemory());
                var lines = new string(buffer, 0, Math.Min(length, buffer.Length - 1))
                    .ReplaceLineEndings("\n").Split('\n');
                text = string.Join('\n', lines.Take(200).Select((line, index) => $"{index + 1,4}  {line}"));
                if (length == buffer.Length || lines.Length > 200)
                    text += "\n预览已截断。";
            }
        }
        catch (Exception error)
        {
            text = LocalMediaPreviewSource.IsRasterCandidate(path) ? UiText.T("无法读取图像预览。") : error.Message;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (request != _fileRequest)
            {
                image?.Dispose();
                return;
            }
            _liveFileText = text;
            InspectorImage = image;
            OnPropertyChanged(nameof(InspectorFileText));
            OnPropertyChanged(nameof(InspectorFileLines));
        });
    }

    public string InspectorFileText
    {
        get
        {
            if (!IsStaticPreview) return _liveFileText;

            return ActiveInspectorFile?.FileName switch
            {
                "ProviderModelPicker.axaml" => "40  <StackPanel Spacing=\"8\">\n41    <TextBox Name=\"ModelSearchField\" />\n42    <ItemsControl ItemsSource=\"{Binding PickerModels}\" />\n43  </StackPanel>",
                "Composer.axaml" => "7  <Grid Margin=\"40,0,26,20\">\n8    <Border Classes=\"card\">\n9      <TextBox Name=\"MessageInput\" AcceptsReturn=\"True\" />\n10   </Border>",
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
        if (tab == "Preview") SyncPreviewProject();
        ActiveRightPanelTab = tab;
        IsRightPanelOpen = true;
        if (IsStaticPreview && tab is ("Diff" or "Files"))
            ActiveInspectorFile ??= InspectorFiles.FirstOrDefault();
        if (tab == "Terminal")
        {
            IsTerminalOpen = false;
            EnsureTerminal();
        }
        if (tab == "Side Thread" && SideThread is null && ActiveThread is { } thread)
            SelectSideThread(thread);
    }

    [RelayCommand]
    private void OpenFileInRightPanel(InlineFileReference file)
    {
        // Reselect by path, updating the target line without adding a duplicate tab.
        var previous = OpenFiles.FirstOrDefault(item => item.FullPath == file.FullPath);
        if (previous is null)
            OpenFiles.Add(file);
        else if (previous != file)
            OpenFiles[OpenFiles.IndexOf(previous)] = file;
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
        if (IsTerminalOpen)
            EnsureTerminal();
    }

    [RelayCommand]
    private void AddTerminal()
    {
        CreateTerminal();
        if (!IsInspectorTerminal)
            IsTerminalOpen = true;
    }

    private void CreateTerminal()
    {
        var number = _nextTerminal++;
        var cwd = IsStaticPreview ? DemoConversation.Root : InspectorWorkingDirectory;
        var initial = $"LiberCode Shell · {cwd}";
        var terminal = new TerminalTab($"terminal-{number}", $"Terminal {number}", initial,
            IsStaticPreview ? null : cwd, CurrentProject?.Configuration.RemoteHost);
        Terminals.Add(terminal);
        ActiveTerminal = terminal;
    }

    [RelayCommand]
    private async Task ExecuteTerminalCommand()
    {
        var cmd = TerminalCommandInput.Trim();
        if (cmd.Length == 0) return;
        TerminalCommandInput = "";
        await RunInTerminalAsync(cmd);
    }

    public async Task RunInTerminalAsync(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return;
        if (_worktreeMaintenance.CurrentCount == 0)
        {
            ShowInspectorFeedback(UiText.T("工作树正在更新，请稍后再试。"));
            return;
        }
        EnsureTerminal();
        if (!IsInspectorTerminal)
            IsTerminalOpen = true;
        if (ActiveTerminal is { } terminal)
            await terminal.RunCommandAsync(command);
    }

    partial void OnActiveTerminalChanged(TerminalTab? oldValue, TerminalTab? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
    }

    [RelayCommand]
    private void SelectTerminal(TerminalTab terminal) => ActiveTerminal = terminal;

    [RelayCommand]
    private void CloseTerminal()
    {
        if (ActiveTerminal is null)
            return;
        var closing = ActiveTerminal;
        foreach (var key in _projectActionTerminals.Where(entry => entry.Value.Terminal == closing).Select(entry => entry.Key).ToArray())
            _projectActionTerminals.Remove(key);
        var index = Terminals.IndexOf(closing);
        Terminals.Remove(closing);
        closing.Dispose();
        ActiveTerminal = Terminals.Count == 0 ? null : Terminals[Math.Clamp(index - 1, 0, Terminals.Count - 1)];
        if (Terminals.Count == 0)
        {
            IsTerminalOpen = false;
            if (InspectorTabs.FirstOrDefault(tab => tab.Id == "Terminal") is { } tab)
                CloseInspectorTab(tab);
        }
    }

    [ObservableProperty]
    private string _sideMessageFeedback = "";

    [RelayCommand]
    private void SendSideReply()
    {
        if (IsViewingNativeAgent) return;
        if (SideThread is { } thread && !string.IsNullOrWhiteSpace(SideReply))
        {
            if (!IsStaticPreview && ActiveThread is { } source && source.ThreadId != thread.ThreadId)
            {
                var feedback = SendToConversation(source, thread, SideReply.Trim());
                SideMessageFeedback = feedback ?? "";
                if (feedback is null) SideReply = "";
                return;
            }
            if (!_sideRepliesByThread.TryGetValue(thread.ThreadId, out var replies))
                _sideRepliesByThread.Add(thread.ThreadId, replies = []);
            replies.Add(SideReply.Trim());
            SideReplies.Add(SideReply.Trim());
            SideReply = "";
        }
    }

    partial void OnPreviewAddressChanged(string value)
    {
        if (_resettingPreviewScope) return;
        _previewAddressSession.Edit(value);
        NotifyPreviewAddress();
    }

    [RelayCommand]
    private void RefreshPreview()
    {
        SyncPreviewProject();
        _previewAddressSession.Validate();
        DisplayedPreviewAddress = _previewAddressSession.DisplayedAddress;
        NotifyPreviewAddress();
    }

    [RelayCommand]
    private void RestorePreviewAddress(PreviewAddressSession.RestoreRequest? request)
    {
        SyncPreviewProject();
        if (!_previewAddressSession.TryRestore(request)) return;
        PreviewAddress = _previewAddressSession.Input;
    }

    private void NotifyPreviewAddress()
    {
        OnPropertyChanged(nameof(PreviewAddressStatus));
        OnPropertyChanged(nameof(PreviewAddressRecovery));
        OnPropertyChanged(nameof(CanRestorePreviewAddress));
    }

    private static (string Id, string Location, string Host, string Checkout)? PreviewProjectScope(
        ProjectOption? project, string checkout) =>
        project is { IsArchived: false } ? (project.Id, project.Location, project.Configuration.RemoteHost ?? "", checkout) : null;

    private static bool SamePreviewScope((string Id, string Location, string Host, string Checkout)? left,
        (string Id, string Location, string Host, string Checkout)? right)
    {
        if (left is not { } a || right is not { } b) return left is null && right is null;
        if (a.Id != b.Id || a.Host != b.Host) return false;
        var paths = a.Host.Length == 0 ? ProjectWorkspace.PathComparer : StringComparer.Ordinal;
        return paths.Equals(a.Location, b.Location) && paths.Equals(a.Checkout, b.Checkout);
    }

    private void SyncPreviewProject()
    {
        var next = PreviewProjectScope(CurrentProject, ComposerDirectory(ActiveThread));
        if (_previewScopeInitialized && SamePreviewScope(_previewProject, next)) return;
        _previewScopeInitialized = true;
        _previewProject = next;

        // Preview is address-only and temporary. Keep the values for the same
        // checkout across conversation or tab switches; never carry them into
        // another checkout or store potentially private addresses on disk.
        _resettingPreviewScope = true;
        try
        {
            var initial = IsStaticPreview ? "http://localhost:5173/history" : "";
            _previewAddressSession.BeginScope(initial,
                allowRestore: IsStaticPreview || next is { Host.Length: 0 });
            DisplayedPreviewAddress = _previewAddressSession.DisplayedAddress;
            PreviewAddress = _previewAddressSession.Input;
        }
        finally { _resettingPreviewScope = false; }
        NotifyPreviewAddress();
    }

    private void RefreshInspector(bool switchedThread)
    {
        SyncPreviewProject();
        OnPropertyChanged(nameof(CurrentProjectActions));
        if (switchedThread)
        {
            ActiveInspectorFile = null;
            OpenFiles.Clear();
            ClearViewedAgent();
            SideThread = null;
            SideReplies.Clear();
            SideReply = "";
            SideMessageFeedback = "";
            if (IsSideThreadTab && ActiveThread is { } thread)
                SelectSideThread(thread);
        }
        if (!IsStaticPreview)
        {
            if (switchedThread)
            {
                _liveFiles = [];
                _liveDiffLines = [];
                OnPropertyChanged(nameof(InspectorFiles));
                OnPropertyChanged(nameof(InspectorFolders));
                OnPropertyChanged(nameof(InspectorDiffLines));
                RefreshLiveInspector();
            }
            return;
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
