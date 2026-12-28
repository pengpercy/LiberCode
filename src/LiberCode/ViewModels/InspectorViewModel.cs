using LiberCode.Providers;
using LiberCode.Core.Projects;
using Avalonia;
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
    private readonly Task<InteractivePtySession>? _ptySession;
    private readonly Task<TerminalSession>? _session;
    private readonly TaskCompletionSource<int?> _naturalExit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _ownedDrawerExitTracked;
    private readonly bool _isLocalLinuxPty;
    private readonly ControlledSshPtyPlan? _controlledSsh;
    private readonly CancellationTokenSource? _terminalStartup;
    private InteractiveTerminalKind? _transport;
    private bool _transportFailed;
    private int _terminalColumns = 110, _terminalRows = 32;
    private bool _resizeErrorReported;
    private volatile bool _disposed;
    private Action? _cancelLifecycle;

    [ObservableProperty]
    private bool _isSelected;
    private readonly TerminalOutputBuffer _transcript = new();

    public string Id { get; }
    public string Title { get; }
    internal int? DisplayNumber { get; init; }
    public string? WorkingDirectory { get; }
    public string? RemoteHost { get; }
    internal ProjectActionRoute? LifecycleRoute { get; private init; }
    internal ProjectActionRoute? InteractiveRoute { get; set; }
    public VtScreenBuffer ScreenBuffer { get; } = new(110, 32);

    public string? TransportDescription => LifecycleRoute is not null
        ? UiText.T("项目操作输出（只读）。") : _transportFailed
        ? UiText.T("终端未能启动。") : string.IsNullOrWhiteSpace(WorkingDirectory)
        ? UiText.T("静态终端预览")
        : _isLocalLinuxPty ? UiText.T("此终端使用本机 Linux PTY。")
        : _transport switch
        {
            InteractiveTerminalKind.WindowsConPty => UiText.T("Windows ConPTY（支持调整终端尺寸）。"),
            InteractiveTerminalKind.MacPty => UiText.T("macOS 原生 PTY（支持调整终端尺寸）。"),
            InteractiveTerminalKind.SshPty => UiText.T("SSH PTY 已确认（支持调整终端尺寸）。"),
            InteractiveTerminalKind.LocalScriptPty => UiText.T("本机 PTY（不支持调整终端尺寸）。"),
            InteractiveTerminalKind.Redirected => UiText.T("重定向输入输出，不是 PTY。"),
            _ when _controlledSsh is not null => UiText.T("正在确认 SSH PTY…"),
            _ => UiText.T("正在启动终端…")
        };

    [ObservableProperty]
    private string _output;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInputFeedback))]
    private string _inputFeedback = "";

    public bool HasInputFeedback => InputFeedback.Length != 0;

    public TerminalTab(string id, string title, string initialOutput, string? workingDirectory = null, string? remoteHost = null)
        : this(id, title, initialOutput, workingDirectory, remoteHost, localPty: null) { }

    internal TerminalTab(string id, string title, string initialOutput, LocalLinuxPtyLaunchPlan localPty)
        : this(id, title, initialOutput, localPty.WorkingDirectory, remoteHost: null, localPty) { }

    internal TerminalTab(string id, string title, string initialOutput, ControlledSshPtyPlan controlledSsh)
        : this(id, title, initialOutput, controlledSsh.Directory, controlledSsh.Host, localPty: null,
            controlledSsh: controlledSsh) { }

    private TerminalTab(string id, string title, string initialOutput, string? workingDirectory, string? remoteHost,
        LocalLinuxPtyLaunchPlan? localPty, bool projectLifecycle = false, ControlledSshPtyPlan? controlledSsh = null)
    {
        Id = id;
        Title = title;
        WorkingDirectory = workingDirectory;
        RemoteHost = remoteHost;
        _isLocalLinuxPty = localPty is not null;
        _controlledSsh = controlledSsh;
        if (!string.IsNullOrWhiteSpace(initialOutput))
            _transcript.Append(initialOutput);
        _output = _transcript.ReadForPublication();

        if (projectLifecycle) return;

        // A local PTY can ask for its background before the canvas is bound.
        // Seed the buffer from the app palette on its UI thread; the attached
        // canvas then supplies its actual paint color, including host overrides.
        if (Dispatcher.UIThread.CheckAccess() && Avalonia.Application.Current is { } app)
        {
            var color = LiberCode.Controls.TerminalCanvas.SurfaceBackgroundFor(app.ActualThemeVariant);
            ScreenBuffer.SetReportedBackground(color.R, color.G, color.B);
        }
        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            if (!string.IsNullOrWhiteSpace(initialOutput))
                ScreenBuffer.FeedText(initialOutput + "\r\n");
            return;
        }

        if (localPty is not null)
        {
            _session = Task.Run(() => TerminalSession.StartLocalLinuxPty(id, localPty, AppendLine));
            _ = ReportLifecycleAsync(_session);
        }
        else
        {
            if (controlledSsh is not null)
            {
                _terminalStartup = new();
                var token = _terminalStartup.Token;
                _ptySession = Task.Run(() => InteractivePtySession.StartControlledSshAsync(id, controlledSsh, 110, 32, ScreenBuffer, token));
            }
            else
            {
                _ptySession = Task.Run(() => new InteractivePtySession(id, workingDirectory,
                    string.IsNullOrEmpty(remoteHost) ? null : ProviderSetup.StartSshProjectShell(remoteHost, workingDirectory), 110, 32, ScreenBuffer));
            }
            _ = AttachPtyAsync(_ptySession);
        }
    }

    internal static TerminalTab ForUnavailableSsh(string id, string title, int displayNumber) => new(id, title,
        UiText.T("SSH PTY 不可用：需要已登记的设备、有效工作目录及本机 PTY 支持。"))
        { _transportFailed = true, DisplayNumber = displayNumber };

    internal static TerminalTab ForProjectLifecycle(string id, string title, ProjectActionRoute route, Action cancel) =>
        new(id, title, "", route.Checkout, remoteHost: null, localPty: null, projectLifecycle: true)
        { _cancelLifecycle = cancel, LifecycleRoute = route };

    internal void AppendLifecycleText(string line) => AppendLine(line);
    internal void AppendLifecycleStatus(string line) => AppendLine(line, hostStatus: true);
    internal void ReleaseLifecycleCancellation() => _cancelLifecycle = null;

    // Once explicitly inspected, a transcript is no longer just the
    // transient drawer's default session; preserve it across route switches.
    internal bool KeepCompletedInspectorTranscript { get; set; }
    internal Task<int?> NaturalExit => _naturalExit.Task;

    // Completion can already be observed on the transport while its owning
    // UI exit callback is still pending. Do not select that tab in the gap.
    internal bool CanBecomeOwnedDrawerExitSuccessor => !_disposed && !NaturalExit.IsCompleted &&
        (_ptySession is not { IsCompleted: true } startup ||
            startup.IsCompletedSuccessfully && !startup.Result.Completion.IsCompleted);

    internal bool CanReportLocalMouse => !_disposed && _ptySession is { IsCompletedSuccessfully: true } ready &&
        ready.Result.Kind is (InteractiveTerminalKind.LinuxNativePty or InteractiveTerminalKind.MacPty or
            InteractiveTerminalKind.WindowsConPty) && !ready.Result.Completion.IsCompleted;

    internal Task SendOwnedMouseReportAsync(byte[] bytes, long revision, CancellationToken token,
        TerminalMousePixelGeometry? pixels = null) =>
        CanReportLocalMouse && _ptySession is { IsCompletedSuccessfully: true } ready
            ? ready.Result.TryWriteMouseReportAsync(bytes, revision, token, pixels)
            : Task.CompletedTask;
    internal Task SendOwnedAlternateWheelAsync(TerminalAlternateWheelMode mode, int rows, CancellationToken token) =>
        CanReportLocalMouse && RemoteHost is null && LifecycleRoute is null &&
        _ptySession is { IsCompletedSuccessfully: true } ready
            ? ready.Result.TryWriteAlternateWheelAsync(mode, rows, token)
            : Task.CompletedTask;

    internal Task SendOwnedTrackedWheelAsync(TerminalTrackedWheelMode mode, int row, int column, int rows,
        CancellationToken token) =>
        CanReportLocalMouse && RemoteHost is null && LifecycleRoute is null &&
        _ptySession is { IsCompletedSuccessfully: true } ready
            ? ready.Result.TryWriteTrackedWheelAsync(mode, row, column, rows, token)
            : Task.CompletedTask;

    internal bool TryTrackOwnedDrawerExit() => Interlocked.Exchange(ref _ownedDrawerExitTracked, 1) == 0;

    internal Task WaitForStartupAsync(CancellationToken token)
    {
        Task? startup = _ptySession is { } pty ? pty : _session;
        return startup?.WaitAsync(token) ?? Task.CompletedTask;
    }

    internal async Task WatchForegroundCommandAsync(Action<string?> changed, CancellationToken token)
    {
        if (_disposed || RemoteHost is not null || LifecycleRoute is not null || _ptySession is not { } startup) return;
        var pty = await startup.WaitAsync(token);
        if (!_disposed && pty.Kind == InteractiveTerminalKind.LinuxNativePty)
            await pty.WatchForegroundCommandAsync(changed, token);
    }

    internal PreviewTerminalOwner? PinLocalPreviewOwner()
    {
        if (_disposed || RemoteHost is not null || LifecycleRoute is not null || WorkingDirectory is null) return null;
        return _ptySession is { IsCompletedSuccessfully: true } pty ? pty.Result.PinLocalPreviewOwner() :
            _session is { IsCompletedSuccessfully: true } basic ? basic.Result.PinLocalPreviewOwner() : null;
    }

    private async Task AttachPtyAsync(Task<InteractivePtySession> startup)
    {
        InteractivePtySession pty;
        try { pty = await startup; }
        catch (Exception error)
        {
            _naturalExit.TrySetResult(null);
            if (_disposed) return;
            _transportFailed = true;
            OnPropertyChanged(nameof(TransportDescription));
            AppendLine(UiText.T(error is TerminalLaunchException { InnerException: DirectoryNotFoundException }
                ? "终端工作目录不可用，未启动。"
                : error is ControlledSshPtyException ssh ? ssh.Failure switch
            {
                ControlledSshPtyFailure.Timeout => "确认 SSH PTY 超时，未开启终端。",
                ControlledSshPtyFailure.DirectoryUnavailable => "SSH 工作目录不可用，未开启终端。",
                ControlledSshPtyFailure.PseudoterminalRefused => "SSH 服务器未提供 PTY，未开启终端。",
                ControlledSshPtyFailure.ConnectionFailed => "无法连接 SSH。请检查设备、主机密钥和登录。",
                _ => "无法确认 SSH PTY，未开启终端。"
            } : "终端未能启动。请检查 shell、工作目录或 SSH 配置。"));
            return;
        }
        finally { _terminalStartup?.Dispose(); }

        if (_disposed)
        {
            pty.Dispose();
            return;
        }

        _transport = pty.Kind;
        OnPropertyChanged(nameof(TransportDescription));
        Resize(_terminalColumns, _terminalRows);
        // Mirror PTY screen updates into this tab's ScreenBuffer reference.
        try
        {
            var result = await pty.Completion;
            if (result is { } exitCode)
            {
                var msg = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture, UiText.T("终端已退出（退出码 {0}）。"), exitCode);
                AppendLine(msg);
                pty.Buffer.FeedText("\r\n" + msg + "\r\n");
            }
            _naturalExit.TrySetResult(result);
        }
        catch (Exception)
        {
            _naturalExit.TrySetResult(null);
            var msg = UiText.T("无法确认终端的退出状态。");
            AppendLine(msg);
            pty.Buffer.FeedText("\r\n" + msg + "\r\n");
        }
    }

    public void SendText(string text) => SendTextCore(text, default);

    // A fallback long clipboard paste can remain in the native startup gate
    // after this call returns. Preserve the canvas visit without blocking
    // ordinary short keys that may bring the terminal into raw mode.
    internal void SendOwnedClipboardText(string text, CancellationToken attachment) =>
        SendTextCore(text, attachment);

    private void SendTextCore(string text, CancellationToken attachment)
    {
        if (_disposed || string.IsNullOrEmpty(text) || attachment.IsCancellationRequested) return;
        if (_ptySession is { IsCompletedSuccessfully: true } ptyTask)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            var input = ptyTask.Result.SubmitStartupInputAsync(bytes, out var mayDefer, attachment);
            if (input is null) _ = WriteInteractiveAsync(ptyTask.Result, bytes);
            else if (mayDefer) _ = ReportStartupInputAsync(input, attachment,
                attachment.CanBeCanceled ? ptyTask : null);
        }
    }

    internal Task SendBracketedPasteAsync(string text, CancellationToken attachment) =>
        TrySendOwnedPasteAsync(text, bracketed: true, attachment);

    internal Task<bool> TrySendLargePlainPasteAsync(string text, CancellationToken attachment) =>
        TrySendOwnedPasteAsync(text, bracketed: false, attachment);

    private async Task<bool> TrySendOwnedPasteAsync(string text, bool bracketed, CancellationToken attachment)
    {
        if (_disposed || _ptySession is not { IsCompletedSuccessfully: true } pty) return false;
        var result = await pty.Result.TryWritePasteWithResultAsync(text, bracketed, attachment);
        if (result is null) return false;
        // Canvas detachment or Ctrl+C cancels this visit, not a replacement pane with the same ID.
        if (!_disposed && !attachment.IsCancellationRequested && ReferenceEquals(_ptySession, pty))
            ApplyInputResult(result.Value);
        return true;
    }

    internal Task SendInterruptAsync(CancellationToken attachment) =>
        !_disposed && !attachment.IsCancellationRequested && _ptySession is { IsCompletedSuccessfully: true } pty
            ? pty.Result.InterruptAsync(attachment) : Task.CompletedTask;

    public void SendBytes(byte[] bytes)
    {
        if (_disposed || bytes.Length == 0) return;
        if (_ptySession is { IsCompletedSuccessfully: true } ptyTask)
            _ = WriteInteractiveAsync(ptyTask.Result, bytes, control: true);
    }

    private async Task ReportStartupInputAsync(Task<TerminalUserInputResult> input,
        CancellationToken attachment, Task<InteractivePtySession>? expectedTerminal)
    {
        var result = await input.ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && !attachment.IsCancellationRequested &&
                (expectedTerminal is null || ReferenceEquals(_ptySession, expectedTerminal)))
                ApplyInputResult(result);
        });
    }

    private void ApplyInputResult(TerminalUserInputResult result)
    {
        InputFeedback = result switch
        {
            TerminalUserInputResult.RejectedBeforeWrite =>
                UiText.T("长输入未发送。终端未就绪或待发送内容已满，请稍后重试。"),
            TerminalUserInputResult.DeliveryUncertain =>
                UiText.T("无法确认长输入是否完整送达。请检查终端后再试。"),
            TerminalUserInputResult.Written => "",
            _ => InputFeedback
        };
    }

    private static async Task WriteInteractiveAsync(InteractivePtySession terminal, byte[] bytes, bool control = false)
    {
        try
        {
            await (control ? terminal.WriteUserControlAsync(bytes) : terminal.WriteBytesAsync(bytes)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException) { }
    }

    public void Resize(int cols, int rows)
    {
        _terminalColumns = cols;
        _terminalRows = rows;
        if (_ptySession is not { IsCompletedSuccessfully: true } ptyTask)
        {
            ScreenBuffer.Resize(cols, rows);
            return;
        }
        try { ptyTask.Result.Resize(cols, rows); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or
            System.Runtime.InteropServices.ExternalException)
        {
            if (_resizeErrorReported || _disposed) return;
            _resizeErrorReported = true;
            AppendLine(UiText.T("终端无法应用新的尺寸。"));
        }
    }

    private async Task ReportLifecycleAsync(Task<TerminalSession> startup)
    {
        TerminalSession session;
        try { session = await startup; }
        catch (Exception)
        {
            _naturalExit.TrySetResult(null);
            AppendLine(UiText.T("终端未能启动。请检查 shell、工作目录或 SSH 配置。"));
            return;
        }

        try
        {
            var result = await session.Completion;
            if (result is { } exitCode)
                AppendLine(string.Format(
                    System.Globalization.CultureInfo.CurrentCulture, UiText.T("终端已退出（退出码 {0}）。"), exitCode));
            _naturalExit.TrySetResult(result);
        }
        catch (Exception)
        {
            _naturalExit.TrySetResult(null);
            AppendLine(UiText.T("无法确认终端的退出状态。"));
        }
    }

    public async Task RunCommandAsync(string command)
    {
        if (string.IsNullOrWhiteSpace(command) || _disposed || LifecycleRoute is not null) return;
        if (_ptySession is { } ptyTask)
        {
            try { await (await ptyTask).WriteCommandAsync(command); }
            catch (Exception error) { AppendLine(error.Message); }
            return;
        }
        if (_session is null)
        {
            AppendLine($"› {command}");
            AppendLine(UiText.T("静态终端预览"));
            return;
        }

        TerminalSession session;
        try { session = await _session; }
        catch (Exception) { return; }
        if (_disposed) return;

        AppendLine($"› {command}");
        try { await Task.Run(() => session.WriteCommandAsync(command)); }
        catch (Exception error)
        {
            AppendLine(error.Message);
        }
    }

    private void AppendLine(string line) => AppendLine(line, hostStatus: false);

    private void AppendLine(string line, bool hostStatus)
    {
        if (_disposed) return;
        if (hostStatus) ScreenBuffer.FeedHostStatusLine(line);
        else ScreenBuffer.FeedText(line + "\r\n");
        if (_transcript.Append(line))
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed && _transcript.TryReadPendingPublication(out var output) && !_disposed)
                    Output = output;
            });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _naturalExit.TrySetResult(null);
        _transcript.Close();
        try { _terminalStartup?.Cancel(); }
        catch (ObjectDisposedException) { }
        Interlocked.Exchange(ref _cancelLifecycle, null)?.Invoke();
        if (_ptySession is { } ptyStartup)
            _ = Task.Run(async () =>
            {
                try { (await ptyStartup).Dispose(); }
                catch { }
            });
        if (_session is { } startup)
            _ = Task.Run(async () =>
            {
                try { (await startup).Dispose(); }
                catch { }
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
        EnumerateTimelineHistory().Select(turn => turn.Model?.Record ?? turn.Record)
        .SelectMany(turn => turn.ReferencedFiles).DistinctBy(file => file.FullPath).ToArray();
    public IReadOnlyList<InspectorFolder> InspectorFolders => InspectorFiles
        .GroupBy(file => Path.GetDirectoryName(file.FullPath) ?? "")
        .Select(group => new InspectorFolder(IsStaticPreview ? FolderLabel(group.Key) : Path.GetRelativePath(InspectorWorkingDirectory, group.Key), group.ToArray())).ToArray();
    private static string FolderLabel(string path) => path.Length == 0 ? "工作区" :
        path.StartsWith(DemoConversation.Root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? Path.GetRelativePath(DemoConversation.Root, path) : path;

    public ObservableCollection<TerminalTab> Terminals { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowThreadHeaderDetails))]
    private bool _isRightPanelOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowThreadHeaderDetails))]
    private bool _isRightPanelMaximized;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInspectorGuide), nameof(IsDiffTab), nameof(ShowsWorkspaceDiff), nameof(IsFilesTab),
        nameof(IsPreviewTab), nameof(IsSideThreadTab), nameof(IsInspectorTerminal), nameof(IsPullRequestTab), nameof(IsGitLabTab), nameof(IsLinkedItemsTab), nameof(IsDevicesTab), nameof(IsConversationIssueTab))]
    private string _activeRightPanelTab = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InspectorFileText), nameof(InspectorDiffLines), nameof(InspectorFileLines), nameof(HasMediaPreview), nameof(CanOpenDocxSections))]
    private InlineFileReference? _activeInspectorFile;

    [ObservableProperty]
    private bool _isTerminalOpen;

    [ObservableProperty]
    private TerminalTab? _activeTerminal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTerminalSinglePane), nameof(IsTerminalSplitHorizontalView), nameof(IsTerminalSplitVerticalView))]
    private TerminalTab? _secondaryTerminal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTerminalSinglePane), nameof(IsTerminalSplitHorizontalView), nameof(IsTerminalSplitVerticalView))]
    private bool _isTerminalSplitHorizontal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTerminalSinglePane), nameof(IsTerminalSplitHorizontalView), nameof(IsTerminalSplitVerticalView))]
    private bool _isTerminalSplitVertical;

    public bool IsTerminalSinglePane => SecondaryTerminal is null || (!IsTerminalSplitHorizontal && !IsTerminalSplitVertical);
    public bool IsTerminalSplitHorizontalView => SecondaryTerminal is not null && IsTerminalSplitHorizontal;
    public bool IsTerminalSplitVerticalView => SecondaryTerminal is not null && IsTerminalSplitVertical;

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
        var label = PreviewAddressPolicy.RedactedDisplayLabel(DisplayedPreviewAddress);
        if (label.Length == 0) return "";
        if (_previewAddressSession.IsDirty || _previewAddressSession.Error == PreviewAddressError.None)
            return "\n" + label;
        return "\n" + string.Format(System.Globalization.CultureInfo.CurrentCulture,
            UiText.T("保留上次有效地址：{0}"), label);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsEditorLabel))]
    private string _detailsEditor = "VS Code";
    public string DetailsEditorLabel => string.Format(UiText.T("在 {0} 中打开"), DetailsEffectiveEditor);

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
    [NotifyPropertyChangedFor(nameof(HasMediaPreview), nameof(HasInspectorImageNaturalDimensions))]
    private Bitmap? _inspectorImage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInspectorImageNaturalDimensions))]
    private string _inspectorImageNaturalDimensions = "";

    public bool HasInspectorImageNaturalDimensions => InspectorImage is not null && InspectorImageNaturalDimensions.Length > 0;

    [ObservableProperty]
    private string _inspectorWorkspaceStatus = "";

    internal string InspectorViewportCheckout => InspectorWorkingDirectory;
    internal bool CanUseFileTreeClipboardMenu => !IsOrchestrationClosing;
    internal bool CanShowLocalFileTreePathHint => !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false };

    internal string? InspectorSourceViewportProjectId => CurrentProject is { IsRemote: false } project ? project.Id : null;
    internal bool InspectorSourceViewportReady { get; private set; }
    // Keep only the bounded, fully decoded snapshot. Numbered presentation
    // rows omit the tail of long files and cannot reproduce original newlines.
    internal string? InspectorSelectableSource { get; private set; }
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
                        }) { MissingNewline = line.MissingNewline }));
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
        if (value is not null) ClearClosedOwnedFileTab();
        ++_fileTreeRevealViewEpoch;
        SynchronizeInspectorFileTabs();
        CancelSourceLineReview();
        ClearSourceRangeReview();
        ResetInspectorTextEdit(keepDraft: true);
        ReloadInspectorFilePreview(value);
    }

    private void ReloadInspectorFilePreview(InlineFileReference? value)
    {
        ResetInspectorSqlite();
        ResetInspectorSvg();
        ResetInspectorHtml();
        ResetInspectorWorkbook();
        ResetInspectorEpub();
        StopInspectorDocxWatch();
        ResetObservedInspectorSource();
        _inspectorDocxSelection = null;
        IsInspectorDocxPreviewStale = false;
        InspectorDocxMedia = null;
        ResetInspectorNotebook();
        ResetInspectorOdt();
        CanEditInspectorText = false;
        InspectorTextSaveStatus = "";
        InspectorCopyFeedback = "";
        ResetInspectorDelimitedGrid();
        InspectorDelimitedSummary = "";
        SetInspectorArchive(null);
        if (IsStaticPreview) return;
        var request = ++_fileRequest;
        if (_largeMarkdownSource is not null)
        {
            _largeMarkdownSource = null;
            OnPropertyChanged(nameof(CanPreviewLargeMarkdown));
        }
        InspectorSourceViewportReady = false;
        InspectorSelectableSource = null;
        _reviewSnapshot = null;
        NotifySourceLineReview();
        NotifySourceRangeReview();
        ResetInspectorPdf();
        InspectorStyledDocument = null;
        _liveFileText = "";
        var previous = InspectorImage;
        InspectorImageNaturalDimensions = "";
        InspectorImage = null;
        if (previous is not null)
            Dispatcher.UIThread.Post(previous.Dispose, DispatcherPriority.Background);
        if (value is not null)
        {
            // Search locations belong to the verified snapshot, not a second read of the
            // same pathname. Consume only the exact reference in this synchronous activation.
            if (_openingContent is { } opening && ReferenceEquals(value, opening.File))
            {
                _openingContent = null;
                _liveFileText = opening.Preview.Numbered;
                InspectorSelectableSource = opening.Preview.Source;
                InspectorSourceViewportReady = true;
                CanEditInspectorText = opening.Preview.IsUtf8;
                UpdateSourceLineReviewAfterLoad();
                UpdateSourceRangeReviewAfterLoad();
                OnPropertyChanged(nameof(InspectorFileText));
                OnPropertyChanged(nameof(InspectorFileLines));
                return;
            }
            if (LocalPdfPreviewSource.IsPdfCandidate(value.FullPath))
            {
                var scope = CaptureInspectorPdfScope(value);
                _ = Task.Run(() => LoadInspectorPdfAsync(scope, request));
                return;
            }

            var root = InspectorWorkingDirectory;
            var roots = InspectorLocalPreviewRoots(root);
            var format = GetExtendedInspectorFormat(value.FullPath);
            var projectId = (format == ExtendedInspectorFormat.Docx && CanObserveInspectorDocx() ||
                format is ExtendedInspectorFormat.Xlsx or ExtendedInspectorFormat.Ods or ExtendedInspectorFormat.Epub or ExtendedInspectorFormat.Notebook or ExtendedInspectorFormat.Odt or ExtendedInspectorFormat.Archive or ExtendedInspectorFormat.Sqlite ||
                PreviewFileFormat.LiteralKind(value.FullPath) == PreviewFileKind.Html ||
                IsInspectorSvgPath(value.FullPath) || DelimitedPreviewReader.DelimiterFor(value.FullPath) is not null) ? CurrentProject?.Id : null;
            var visit = ComposerDraftVisit;
            _ = Task.Run(() => LoadInspectorFileAsync(root, value, request, roots, projectId, visit));
        }
    }

    private string[] InspectorLocalPreviewRoots(string root) => CurrentProject is { IsRemote: false }
        ? [root, .. (LocalCheckoutSettings(root)?.Folders ?? [])
            .Select(folder => ProjectWorkspace.ResolveFolder(root, folder.Path)).OfType<string>()]
        : [];

    private async Task LoadInspectorFileAsync(string root, InlineFileReference file, int request,
        string[] allowedRoots, string? projectId, long visit)
    {
        var path = file.FullPath;
        InspectorDocxSelection? docxSelection = null;
        InspectorDocxMediaPreview? docxMedia = null;
        Bitmap? image = null;
        Bitmap? svgImage = null;
        PixelSize? imageNaturalSize = null;
        StyledTextDocument? richText = null;
        LocalArchivePreview? archive = null;
        IReadOnlyList<WorkspaceSqliteTablePreview>? sqlite = null;
        XlsxPreviewReader.Workbook? workbook = null;
        XlsxSheetPreview? workbookFirst = null;
        OdsWorkbookPreview? odsWorkbook = null;
        SavedNotebookDocument? notebook = null;
        OdtDocumentPreview? odt = null;
        EpubBookPreview? epub = null;
        StaticHtmlDocument? html = null;
        string text = "";
        var delimitedSummary = "";
        XlsxSheetPreview? delimitedGrid = null;
        var canEditText = false;
        var sourceViewportReady = false;
        InspectorFileVersion? largeMarkdown = null;
        ReviewSnapshot? review = null;
        string? selectableSource = null;
        var observeUtf8 = false;
        var observeUtf8Bom = false;
        try
        {
            var route = WorkspaceFilePreviewRoute.Resolve(path, root, allowedRoots);
            if (route is not { Kind: WorkspaceFilePreviewKind.File, Path: { } full })
                text = UiText.T("无法读取当前项目文件");
            else if (LocalMediaPreviewSource.IsRasterCandidate(full))
                (image, text, imageNaturalSize) = await LoadInspectorRasterAsync(full, allowedRoots);
            else if (GetExtendedInspectorFormat(full) is { } format)
            {
                ExtendedInspectorContent? content = null;
                if (format == ExtendedInspectorFormat.Docx && projectId is not null)
                {
                    using var start = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try
                    {
                        if (await ObservedDocxPreview.CaptureAsync(root, full, start.Token) is { } first)
                        {
                            content = ProjectDocxPreview(first.Document);
                            docxSelection = new(file, root, projectId, visit, request, first.Source, first.Digest);
                        }
                    }
                    catch (OperationCanceledException) when (start.IsCancellationRequested) { }
                }
                content ??= await LoadExtendedInspectorPreviewAsync(full, root, allowedRoots, format);
                sqlite = content.Sqlite;
                (text, richText, archive, docxMedia, workbook, epub, workbookFirst, odsWorkbook, notebook, odt) =
                    (content.Text, content.Styled, content.Archive, content.DocxMedia, content.Xlsx, content.Epub, content.XlsxFirst, content.Ods, content.Notebook, content.Odt);
            }
            else if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(full, root, allowedRoots) is { } identity)
            {
                var markdown = IsInspectorMarkdownPath(full);
                var modified = File.GetLastWriteTimeUtc(full);
                var preview = await ReadInspectorTextAsync(full, projectId is not null && IsInspectorSvgPath(full));
                // Discard the result if the reviewed file changed during the read.
                if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(full, root, allowedRoots) != identity)
                    text = UiText.T("无法读取当前项目文件");
                else if (preview.Failure == InspectorTextFailure.None && DelimitedPreviewReader.DelimiterFor(full) is { } delimiter)
                    (text, delimitedSummary, delimitedGrid) = FormatDelimitedInspectorText(preview, delimiter);
                else
                {
                    text = FormatInspectorText(preview);
                    sourceViewportReady = preview.Failure == InspectorTextFailure.None;
                    if (sourceViewportReady && !preview.Truncated)
                    {
                        selectableSource = preview.Text;
                        observeUtf8 = preview.IsStrictObservedUtf8;
                        observeUtf8Bom = preview.Utf8Bom;
                    }
                    if (preview.Digest is { } digest && modified == File.GetLastWriteTimeUtc(full))
                        review = new(new(full, identity, preview.Bytes, modified), digest);
                    if (review is not null && projectId is not null && selectableSource is not null &&
                        preview.IsUtf8 && PreviewFileFormat.LiteralKind(full) == PreviewFileKind.Html)
                        html = StaticHtmlDocument.Parse(selectableSource);
                    if (preview.CapturedSvgBytes is { } svgBytes && modified == File.GetLastWriteTimeUtc(full) &&
                        StaticSvgAttachmentPreview.ValidateCapturedWorkspaceBytes(svgBytes) is { } passive)
                    {
                        try { svgImage = NativeStaticSvgAttachmentPreview.Render(passive, 1024); }
                        catch (OverflowException) { /* Keep the valid original source preview. */ }
                    }
                    if (markdown && sourceViewportReady &&
                        preview is { IsUtf8: true, Bytes: > 0 and <= ReadOnlyMarkdownPreview.MaximumBytes } &&
                        (preview.Truncated || !FitsEditableMarkdownPreview(preview.Text)) &&
                        modified == File.GetLastWriteTimeUtc(full))
                        largeMarkdown = new(full, identity, preview.Bytes, modified);
                    canEditText = preview is { Failure: InspectorTextFailure.None, Truncated: false, IsUtf8: true } &&
                        WorkspaceFilePreviewRoute.Resolve(full, root, [root]).Kind == WorkspaceFilePreviewKind.File;
                }
            }
            else text = UiText.T("无法读取当前项目文件");
        }
        catch (Exception)
        {
            text = LocalMediaPreviewSource.IsRasterCandidate(path)
                ? UiText.T("无法读取图像预览。") : UiText.T("无法读取当前项目文件");
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (request != _fileRequest)
            {
                image?.Dispose();
                svgImage?.Dispose();
                return;
            }
            _liveFileText = text;
            InspectorSelectableSource = selectableSource;
            _reviewSnapshot = review;
            if (html is not null && projectId is not null && selectableSource is not null)
                InstallInspectorHtml(html, file, projectId, root, selectableSource, request, visit);
            InspectorSourceViewportReady = sourceViewportReady;
            CaptureObservedInspectorSource(file, request, review, observeUtf8, observeUtf8Bom, selectableSource);
            UpdateSourceLineReviewAfterLoad();
            UpdateSourceRangeReviewAfterLoad();
            _largeMarkdownSource = largeMarkdown;
            if (largeMarkdown is not null) OnPropertyChanged(nameof(CanPreviewLargeMarkdown));
            CanEditInspectorText = canEditText;
            InspectorDelimitedSummary = delimitedSummary;
            if (delimitedGrid is not null && projectId is not null)
                InstallInspectorDelimitedGrid(delimitedGrid, file, projectId, root, request, visit);
            InspectorStyledDocument = richText;
            if (!IsOrchestrationClosing) InspectorDocxMedia = docxMedia;
            if (docxSelection is not null && OwnsInspectorDocxSelection(docxSelection))
            {
                _inspectorDocxSelection = docxSelection;
                RefreshInspectorDocxWatch();
            }
            if (sqlite is not null && projectId is not null)
                InstallInspectorSqlite(sqlite, file, projectId, root, request, visit);
            SetInspectorArchive(archive, archive is { IsZip: true } && projectId is not null
                ? new(archive, file, projectId, root, request, visit) : null);
            if (workbook is not null && workbookFirst is not null && projectId is not null)
                InstallInspectorWorkbook(workbook, workbookFirst, file, projectId, root, request, visit, text);
            if (odsWorkbook is not null && projectId is not null)
                InstallInspectorOdsWorkbook(odsWorkbook, file, projectId, root, request, visit);
            if (notebook is not null && projectId is not null)
                InstallInspectorNotebook(notebook, file, projectId, root, request, visit);
            if (odt is not null && projectId is not null)
                InstallInspectorOdt(odt, file, projectId, root, request, visit);
            if (epub is not null && projectId is not null)
                InstallInspectorEpub(epub, file, projectId, root, request, visit, text);
            if (request != _fileRequest || !ReferenceEquals(ActiveInspectorFile, file))
            {
                image?.Dispose();
                svgImage?.Dispose();
                return;
            }
            if (svgImage is not null && projectId is not null && selectableSource is not null)
            {
                InstallInspectorSvg(svgImage, file, projectId, root, request, visit, selectableSource);
            }
            else
            {
                svgImage?.Dispose();
                InspectorImage = image;
            }
            if (request == _fileRequest && ReferenceEquals(ActiveInspectorFile, file) && ReferenceEquals(InspectorImage, image))
                InspectorImageNaturalDimensions = image is not null && imageNaturalSize is { } size
                    ? $"{size.Width:N0} × {size.Height:N0}" : "";
            OnPropertyChanged(nameof(InspectorFileText));
            OnPropertyChanged(nameof(InspectorFileLines));
        });
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInspectorStyledDocument))]
    private StyledTextDocument? _inspectorStyledDocument;

    public bool HasInspectorStyledDocument => InspectorStyledDocument is not null;

    [ObservableProperty] private string _inspectorDelimitedSummary = "";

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
    private async Task ToggleRightPanelAsync()
    {
        var request = ++_inspectorOpenFileRequest;
        if (IsRightPanelOpen && IsFilesTab && IsFileViewerVisible && IsInspectorTextEditing &&
            ActiveInspectorFile is { } active)
        {
            var key = CaptureInspectorEditKey();
            if (!await FlushInspectorTextBeforeCloseAsync(active) || request != _inspectorOpenFileRequest ||
                key != CaptureInspectorEditKey() || active != ActiveInspectorFile || !IsRightPanelOpen || !IsFilesTab)
                return;
            if (IsInspectorTextEditing) ResetInspectorTextEdit(keepDraft: true);
        }
        ToggleRightPanelCore();
    }

    private void ToggleRightPanelCore()
    {
        IsRightPanelOpen = !IsRightPanelOpen;
        if (!IsRightPanelOpen)
        {
            IsRightPanelMaximized = false;
            ResetDiffHunkPanel();
            ClearLiveLocalWeb(clearChoices: true);
        }
    }

    [RelayCommand]
    private void ToggleRightPanelMaximized()
    {
        if (IsRightPanelOpen)
            IsRightPanelMaximized = !IsRightPanelMaximized;
    }

    internal async Task<bool> SelectInspectorTabFromUserAsync(string tab, bool keyboardPullRequestList = false,
        Func<bool>? stillAvailable = null, Action? beforeSelect = null, RetainedInspectorSplit? retainedSplit = null)
    {
        var request = ++_inspectorOpenFileRequest;
        if (tab != "Files" && IsFilesTab && IsRightPanelOpen && IsFileViewerVisible &&
            IsInspectorTextEditing && ActiveInspectorFile is { } active)
        {
            var key = CaptureInspectorEditKey();
            if (!await FlushInspectorTextBeforeCloseAsync(active) || request != _inspectorOpenFileRequest ||
                key != CaptureInspectorEditKey() || active != ActiveInspectorFile || !IsFilesTab || !IsRightPanelOpen)
                return false;
            if (stillAvailable?.Invoke() == false) return false;
            if (IsInspectorTextEditing) ResetInspectorTextEdit(keepDraft: true);
        }
        if (stillAvailable?.Invoke() == false) return false;
        beforeSelect?.Invoke();
        if (retainedSplit is not null && (tab != "Terminal" || !CanRevealRetainedInspectorSplit(retainedSplit)))
            return false;
        SelectInspectorTabCore(tab, keyboardPullRequestList, retainedSplit);
        return true;
    }

    [RelayCommand]
    private void SelectInspectorTab(string tab) => SelectInspectorTabCore(tab);

    private void SelectInspectorTabCore(string tab, bool keyboardPullRequestList = false,
        RetainedInspectorSplit? retainedSplit = null)
    {
        _keyboardPullRequestListOwner = tab == "PR" && keyboardPullRequestList && SelectedPullRequest is null
            ? new(CurrentProject?.Id, InspectorWorkingDirectory, ActiveThread?.ThreadId, ComposerDraftVisit) : null;
        if (tab == "Diff") SetRecordedReview(null);
        if (tab != "Files")
        {
            CancelSourceLineReview();
            ClearSourceRangeReview();
        }
        if (tab == "Preview") SyncPreviewProject();
        IsSelectingRetainedInspectorSplit = retainedSplit is not null;
        try
        {
            ActiveRightPanelTab = tab;
            IsRightPanelOpen = true;
        }
        finally { IsSelectingRetainedInspectorSplit = false; }
        if (tab == "Files")
            EnsureFileTreeLoaded();
        if (IsStaticPreview && tab == "Diff")
            ActiveInspectorFile ??= InspectorFiles.FirstOrDefault();
        if (tab == "Terminal")
        {
            if (retainedSplit is null)
            {
                IsTerminalOpen = false;
                EnsureTerminal();
                if (ActiveTerminal is { } terminal) terminal.KeepCompletedInspectorTranscript = true;
            }
            RefreshInspectorTabs();
        }
        if (tab == "Side Thread" && SideThread is null && ActiveThread is { } thread)
            SelectSideThread(thread);
    }

    internal bool CanOpenChatCitation(InlineFileReference file)
    {
        // Chat citations cannot infer an owning checkout from a relative or stale path.
        if (IsStaticPreview || ActiveThread is null || !Path.IsPathFullyQualified(file.FullPath)) return false;
        var root = InspectorWorkingDirectory;
        var roots = InspectorLocalPreviewRoots(root);
        return roots.Length > 0 && WorkspaceFilePreviewRoute.Resolve(file.FullPath, root, roots).Kind == WorkspaceFilePreviewKind.File;
    }

    private int _inspectorOpenFileRequest;

    [RelayCommand]
    private Task OpenFileInRightPanelAsync(InlineFileReference file) => OpenFileInRightPanelCoreAsync(file, null);

    private async Task OpenFileInRightPanelCoreAsync(InlineFileReference file, Func<bool>? ownerRemains,
        ContentPreview? searchPreview = null, bool asPreview = false, bool reselectTab = false, bool requireFile = false)
    {
        ResetStaleInspectorFileTabs();
        if (ownerRemains?.Invoke() == false) return;
        var request = ++_inspectorOpenFileRequest;
        if (!IsStaticPreview)
        {
            var roots = InspectorLocalPreviewRoots(InspectorWorkingDirectory);
            var route = roots.Length == 0
                ? new WorkspaceFilePreviewRoute(WorkspaceFilePreviewKind.Rejected)
                : WorkspaceFilePreviewRoute.Resolve(file.FullPath, InspectorWorkingDirectory, roots);
            if (route.Kind == WorkspaceFilePreviewKind.Explorer)
            {
                if (requireFile) return;
                if (IsRightPanelOpen && IsFilesTab && IsInspectorTextEditing)
                {
                    await BackToInspectorFileTreeAsync();
                    return;
                }
                ShowFileTree();
                SelectInspectorTab("Files");
                return;
            }
            if (route is not { Kind: WorkspaceFilePreviewKind.File, Path: { } full })
            {
                ShowInspectorFeedback(UiText.T("无法读取当前项目文件"));
                return;
            }
            file = file with { FullPath = full };
            if (IsRightPanelOpen && IsFilesTab && IsInspectorTextEditing &&
                ActiveInspectorFile is { } editing && editing != file)
            {
                var editKey = CaptureInspectorEditKey();
                if (!await FlushInspectorTextBeforeCloseAsync(editing) || request != _inspectorOpenFileRequest ||
                    !IsRightPanelOpen || !IsFilesTab || ActiveInspectorFile != editing || CaptureInspectorEditKey() != editKey)
                    return;
                var root = InspectorWorkingDirectory;
                if (WorkspaceFilePreviewRoute.Resolve(file.FullPath, root, InspectorLocalPreviewRoots(root)).Kind !=
                    WorkspaceFilePreviewKind.File) return;
            }
        }

        if (request != _inspectorOpenFileRequest || ownerRemains?.Invoke() == false) return;
        if (searchPreview is not null && ownerRemains?.Invoke() != true) return;
        // Reselect by path, updating the target line without adding a duplicate tab.
        var previous = OpenFiles.FirstOrDefault(item => item.FullPath == file.FullPath);
        if (previous is not null && previous == file) file = previous;
        _openFileScope = CaptureOpenFileScope();
        if (previous is null && asPreview && _previewInspectorFile is { } oldPreview)
        {
            var slot = IndexOfOwnedFileTab(oldPreview);
            if (slot >= 0) OpenFiles.RemoveAt(slot);
            _previewInspectorFile = null;
        }
        if (ReferenceEquals(previous, _previewInspectorFile) && previous is not null)
            _previewInspectorFile = asPreview || reselectTab ? file : null;
        else if (previous is null && asPreview)
            _previewInspectorFile = file;

        if (previous is null)
            OpenFiles.Add(file);
        else if (!ReferenceEquals(previous, file))
            OpenFiles[OpenFiles.IndexOf(previous)] = file;
        if (searchPreview is null) ActiveInspectorFile = file;
        else
        {
            _openingContent = (file, searchPreview);
            try
            {
                if (ActiveInspectorFile == file) ReloadInspectorFilePreview(file);
                else ActiveInspectorFile = file;
            }
            finally { _openingContent = null; }
        }
        SynchronizeInspectorFileTabs();
        IsViewingInspectorFile = true;
        SelectInspectorTab("Files");
        // A deliberate same-file open can leave the tab, source, and line
        // selection unchanged. It still asks the mounted viewport to reveal.
        if (!reselectTab) PublishInspectorSourceReveal(request, file);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task OpenDiffInRightPanelAsync(InlineFileReference? file)
    {
        if (file is null) return;
        if (IsStaticPreview)
        {
            ActiveInspectorFile = file;
            SelectInspectorTab("Diff");
            return;
        }

        // A work-log reference is not a request to open a source tab or
        // read the file. Match only this conversation's exact local path.
        CancelDeferredDiffReveal();
        if (ActiveThread is not { } thread || !Path.IsPathFullyQualified(file.FullPath) ||
            CurrentProject is not { IsRemote: false, IsArchived: false } || IsImportedPreview ||
            IsOrchestrationClosing || !ActiveTurns.Any(turn => !turn.IsReadOnlyConversation &&
                turn.VisibleActivities.Any(item => ReferenceEquals(item.File, file)))) return;
        var scope = new DiffReadingScope(thread.ThreadId, InspectorWorkingDirectory);
        if (WorkspaceFilePreviewRoute.Resolve(file.FullPath, scope.Directory, [scope.Directory]) is not
            { Kind: WorkspaceFilePreviewKind.File, Path: { } path }) return;

        var visit = ComposerDraftVisit;
        var navigation = _inspectorOpenFileRequest + 1;
        await SelectInspectorTabFromUserAsync("Diff");
        if (navigation != _inspectorOpenFileRequest || visit != ComposerDraftVisit ||
            CurrentDiffReadingScope != scope || IsOrchestrationClosing) return;
        _deferredDiffReveal = new(scope, visit, navigation, _workspaceRequest, path, SingleAddedDiffLine(file.LineRange));
        OnPropertyChanged(nameof(DeferredDiffPath));
    }

    // Only explicit drawer commands request focus. Passive tab changes and
    // background project actions must not move the user's insertion point.
    internal event Action<TerminalTab>? DrawerFocusRequested;

    [RelayCommand]
    private void ToggleTerminal()
    {
        IsTerminalOpen = !IsTerminalOpen;
        if (!IsTerminalOpen) return;
        EnsureTerminal();
        if (ActiveTerminal is { } target) DrawerFocusRequested?.Invoke(target);
    }

    [RelayCommand]
    private void AddTerminal()
    {
        CreateTerminal();
        if (IsInspectorTerminal) return;
        IsTerminalOpen = true;
        if (ActiveTerminal is { } target) DrawerFocusRequested?.Invoke(target);
    }

    [RelayCommand]
    private void SplitTerminalRight()
    {
        EnsureTerminal();
        if (_pendingTerminalWorktree is not null && ActiveTerminal is null) return;
        if (SecondaryTerminal is null)
            SecondaryTerminal = CreateDetachedTerminal();
        IsTerminalSplitHorizontal = true;
        IsTerminalSplitVertical = false;
    }

    [RelayCommand]
    private void SplitTerminalDown()
    {
        EnsureTerminal();
        if (_pendingTerminalWorktree is not null && ActiveTerminal is null) return;
        if (SecondaryTerminal is null)
            SecondaryTerminal = CreateDetachedTerminal();
        IsTerminalSplitHorizontal = false;
        IsTerminalSplitVertical = true;
    }

    private int NextTerminalDisplayNumber() =>
        TerminalLabelNumbers.NextAvailable(Terminals.Select(tab => tab.DisplayNumber).OfType<int>());

    private TerminalTab CreateDetachedTerminal(bool retireWithOwnerDrawer = false)
    {
        // A retired display slot is reusable. A session ID is not: async output
        // and project action ownership may still refer to the closed tab.
        var number = NextTerminalDisplayNumber();
        var id = $"terminal-{_nextTerminal++}";
        var cwd = IsStaticPreview ? DemoConversation.Root : InspectorWorkingDirectory;
        var initial = $"LiberCode Shell · {cwd}";
        var title = $"Terminal {number}";
        TerminalTab terminal;
        if (!IsStaticPreview && CurrentProject?.Configuration.RemoteHost is { Length: > 0 } host)
        {
            var registered = Settings.ProviderDevices.Any(device => string.Equals(device.Host, host, StringComparison.Ordinal));
            if (InteractivePtySession.CanStartControlledSsh &&
                ProviderSetup.PrepareControlledSshProjectTerminal(host, cwd, registered) is { } plan)
                terminal = new TerminalTab(id, title, initial, plan) { DisplayNumber = number };
            else
                terminal = TerminalTab.ForUnavailableSsh(id, title, number);
        }
        else
            terminal = new TerminalTab(id, title, initial, IsStaticPreview ? null : cwd) { DisplayNumber = number };
        terminal.InteractiveRoute = CurrentInteractiveTerminalRoute();
        Terminals.Add(terminal);
        if (retireWithOwnerDrawer && terminal.WorkingDirectory is not null)
            TrackOwnedDrawerTerminalExit(terminal);
        return terminal;
    }

    private void CreateTerminal(bool retireWithOwnerDrawer = false)
    {
        ActiveTerminal = CreateDetachedTerminal(retireWithOwnerDrawer);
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
        if (ActiveTerminal?.LifecycleRoute is not null) CreateTerminal();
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
        ObserveRetainedInspectorSplit();
        RefreshInspectorTabs();
    }

    [RelayCommand]
    private void SelectTerminal(TerminalTab terminal)
    {
        if (!Terminals.Contains(terminal)) return;
        if (ReferenceEquals(SecondaryTerminal, terminal) && !ReferenceEquals(ActiveTerminal, terminal))
        {
            if (CaptureRetainedInspectorSplit() is { } split)
                _ = RevealRetainedInspectorSplitAsync(split);
            return;
        }
        if (!CanShowActionTerminal(terminal)) return;
        ActiveTerminal = terminal;
        if (IsRightPanelOpen && IsInspectorTerminal && !IsTerminalOpen)
            terminal.KeepCompletedInspectorTranscript = true;
    }

    [RelayCommand]
    private void CloseTerminal()
    {
        if (SecondaryTerminal is { } secondary)
        {
            SecondaryTerminal = null;
            IsTerminalSplitHorizontal = false;
            IsTerminalSplitVertical = false;
            Terminals.Remove(secondary);
            secondary.Dispose();
            RefreshInspectorTabs();
            return;
        }
        if (ActiveTerminal is null)
            return;
        var closing = ActiveTerminal;
        var ownedDrawerClose = false;
        if (IsTerminalOpen && !(IsRightPanelOpen && IsInspectorTerminal) && Terminals.Contains(closing) &&
            closing is { InteractiveRoute: { ThreadId.Length: > 0, Host: null } owner, RemoteHost: null,
                LifecycleRoute: null, WorkingDirectory.Length: > 0, KeepCompletedInspectorTranscript: false } &&
            owner.Matches(CurrentInteractiveTerminalRoute()) &&
            ProjectWorkspace.PathComparer.Equals(closing.WorkingDirectory, owner.Checkout))
        {
            // The same locally owned drawer chooses the same neighbor whether
            // the user closes its active tab or that tab exits naturally.
            ownedDrawerClose = true;
            ActiveTerminal = FindOwnedDrawerSuccessor(closing, owner);
        }
        RemoveActionTerminal(closing);
        if (ownedDrawerClose)
        {
            if (ActiveTerminal is null) IsTerminalOpen = false;
            RefreshInspectorTabs();
        }
        if (!Terminals.Any(CanShowActionTerminal))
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
        if (!TryGetSideReplyScope(out var source, out var target) || string.IsNullOrWhiteSpace(SideReply)) return;
        var feedback = SendToConversation(source, target, SideReply.Trim());
        SideMessageFeedback = feedback ?? "";
        if (feedback is null) SideReply = "";
    }

    partial void OnPreviewAddressChanged(string value)
    {
        if (_resettingPreviewScope) return;
        ClearLiveLocalWeb(clearChoices: false);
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

        // Addresses and network previews are temporary and checkout-scoped.
        ClearLiveLocalWeb(clearChoices: true);
        OnPropertyChanged(nameof(HasLocalWebControls));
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
        ResetStaleInspectorFileTabs();
        RevalidateRecordedEdit();
        SyncPreviewProject();
        if (ActiveTerminal is { } active && !CanShowActionTerminal(active))
            ActiveTerminal = Terminals.LastOrDefault(CanShowActionTerminal);
        if (SecondaryTerminal is { } secondary && !CanShowActionTerminal(secondary))
        {
            SecondaryTerminal = null;
            IsTerminalSplitHorizontal = false;
            IsTerminalSplitVertical = false;
        }
        if (switchedThread && Terminals.LastOrDefault(tab => tab.LifecycleRoute is not null && CanShowActionTerminal(tab)) is { } owned)
            ActiveTerminal = owned;
        if (switchedThread && ActiveTerminal is null)
            IsTerminalOpen = false;
        OnPropertyChanged(nameof(CurrentProjectActions));
        if (switchedThread)
        {
            ClearSourceRangeReview();
            ActiveInspectorFile = null;
            IsViewingInspectorFile = false;
            CancelFileTreeReload();
            FileTreeSearchQuery = "";
            CancelFileTreeDecoration();
            _fileTreeLoadedRoot = "";
            _previewInspectorFile = null;
            _openFileScope = null;
            OpenFiles.Clear();
            SynchronizeInspectorFileTabs();
            ClearViewedAgent();
            SideThread = null;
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
    private GitHunkLinePreview Preview => GitHunkLinePreview.Measure(Marker, Source);
    public string DisplaySource => Source[..Preview.VisibleLength];
    public string? CutNote => Preview.Omitted == 0 ? null : Preview.FormatNote(UiText.T("…[另有 {0:N0} 个字符]"));

    public GitDiffMissingNewline MissingNewline { get; init; }
    public bool HasMissingNewline => MissingNewline != GitDiffMissingNewline.None;
    public string MissingNewlineLabel => MissingNewline switch
    {
        GitDiffMissingNewline.Old => UiText.T("原版文件末尾无换行"),
        GitDiffMissingNewline.New => UiText.T("当前文件末尾无换行"),
        GitDiffMissingNewline.Both => UiText.T("两侧文件末尾无换行"),
        _ => ""
    };

    internal string? PreviousNumber { get; init; }
    public string ReviewNumber => PreviousNumber is { } old && old != Number ? $"{old} → {Number}" : Number;
    public bool IsAddition => Marker == "+";
    public bool IsRemoval => Marker == "-";
}
