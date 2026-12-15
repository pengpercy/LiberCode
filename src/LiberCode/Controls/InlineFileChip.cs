using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.ViewModels;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;

namespace LiberCode.Controls;

public sealed class InlineFileChip : ContentControl
{
    private static readonly ConditionalWeakTable<IReadOnlyList<InlineFileReference>, IReadOnlyDictionary<string, string>> ParentLabels = new();
    public static readonly StyledProperty<InlineFileReference?> FileProperty =
        AvaloniaProperty.Register<InlineFileChip, InlineFileReference?>(nameof(File));

    public InlineFileReference? File
    {
        get => GetValue(FileProperty);
        set => SetValue(FileProperty, value);
    }

    internal bool CitationOnly { get; init; }
    internal string? RawCodeSpelling { get; init; }
    internal (MarkdownBody Body, ChatTurnViewModel Turn, string Href)? EditorCitation { get; init; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FileProperty)
            Content = File is { } file ? Create(file) : null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = base.MeasureOverride(availableSize);
        if (Content is InlineLinkButton link)
            TextBlock.SetBaselineOffset(this, TextBlock.GetBaselineOffset(link));
        return size;
    }

    internal static string ResolveFileIconKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "FileIcon";
        var trimmed = path.TrimEnd();
        if (trimmed.EndsWith('/') || trimmed.EndsWith('\\')) return "FolderIcon";
        var ext = Path.GetExtension(trimmed).ToLowerInvariant();
        return ext switch
        {
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg" or ".ico" or ".icns" => "ImageFileIcon",
            ".sh" or ".bash" or ".zsh" or ".fish" or ".ps1" or ".bat" or ".cmd" => "TerminalIcon",
            ".cs" or ".fs" or ".vb" or ".ts" or ".tsx" or ".js" or ".jsx" or ".mjs" or ".cjs"
                or ".py" or ".rs" or ".go" or ".java" or ".kt" or ".swift" or ".rb" or ".php"
                or ".c" or ".cc" or ".cpp" or ".h" or ".hpp" or ".axaml" or ".xaml" or ".xml"
                or ".html" or ".htm" or ".css" or ".scss" or ".less" or ".sql"
                or ".json" or ".yaml" or ".yml" or ".toml" or ".csproj" or ".sln" or ".slnx" or ".props" => "CodeIcon",
            _ => "FileIcon"
        };
    }

    internal static bool IsEditorCitationPointerSource(object? source) =>
        source is Visual visual &&
        (visual is InlineLinkButton { Name: "EditorFileCitation", IsEffectivelyEnabled: true } ||
            visual.GetVisualAncestors().OfType<InlineLinkButton>().Any(button =>
                button.Name == "EditorFileCitation" && button.IsEffectivelyEnabled));

    private sealed record EditorFilePress(PointerPressedEventArgs Start, Point Position,
        MainWindowViewModel.LocalEditorCitationGrant Grant, TopLevel Top, MainWindowViewModel Workspace);

    internal Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>>?
        EditorCitationDragTransport { get; set; }

    // Optional headless fixture barrier; production still resolves real file storage and stat.
    internal Func<Task>? BeforeEditorCitationDragStorage { get; set; }

    private Button Create(InlineFileReference file)
    {
        var name = new TextBlock { Text = RawCodeSpelling ?? TranscriptMarkdown.FileReferenceLabel(file), FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        name[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("InlineFileLinkBrush");
        var icon = new SymbolIcon { IconKey = ResolveFileIconKey(file.FullPath), Classes = { "icon", "xs" }, Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        icon[!SymbolIcon.StrokeProperty] = new DynamicResourceExtension("InlineFileLinkBrush");
        var link = new InlineLinkButton(name)
        {
            Classes = { "ghost", "inlineFileLink" },
            MinHeight = 0,
            Padding = new Thickness(2, 0),
            Margin = new Thickness(1, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { icon, name } }
        };
        if (EditorCitation is { } editor)
        {
            link.Name = "EditorFileCitation";
            AutomationProperties.SetName(link, RawCodeSpelling ?? TranscriptMarkdown.FileReferenceLabel(file));
            link.IsEnabled = false;
            Func<Task>? open = null;
            EditorFilePress? press = null;
            EditorFilePress? verifying = null;
            bool suppressPointerClick = false;

            link.AddHandler(PointerPressedEvent, (_, input) =>
            {
                EndPress();
                suppressPointerClick = false;
                if (input.Pointer.Type != PointerType.Mouse || input.ClickCount != 1 ||
                    input.GetCurrentPoint(link).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
                    TopLevel.GetTopLevel(link) is not { } top ||
                    Workspace is not { } senderWorkspace ||
                    senderWorkspace.BindLocalEditorCitation(editor.Turn, editor.Href, file, RawCodeSpelling is not null) is not { } grant ||
                    MainWindowViewModel.IsNetworkEditorCitationPath(grant.Path) || MainWindowViewModel.IsNetworkEditorCitationPath(grant.Root))
                    return;
                press = new(input, input.GetPosition(top), grant, top, senderWorkspace);
                top.AddHandler(PointerMovedEvent, ObserveMove, RoutingStrategies.Tunnel, handledEventsToo: true);
                top.AddHandler(PointerReleasedEvent, ObserveRelease, RoutingStrategies.Tunnel, handledEventsToo: true);
                top.AddHandler(PointerPressedEvent, ObserveNextPress, RoutingStrategies.Tunnel, handledEventsToo: true);
                if (top is Window window)
                {
                    window.Deactivated += InvalidateTop;
                    window.Closed += InvalidateTop;
                }

                // Button's normal press moves focus away from the prose. That
                // can rebuild the InlineUIContainer and destroy the drag source.
                // Own this exact mouse gesture without focusing either control.
                input.Handled = true;
                suppressPointerClick = true;
                input.Pointer.Capture(link);
                if (press is { } captured && !Current(captured)) EndPress();
            }, RoutingStrategies.Tunnel);

            link.AddHandler(KeyDownEvent, (_, _) => suppressPointerClick = false, RoutingStrategies.Tunnel);
            // The original link still owns the gesture; use its top-level tunnel
            // so capture changes within that window cannot starve updates.
            link.PointerCaptureLost += (_, input) =>
            {
                if (press is { } captured && ReferenceEquals(input.Pointer, captured.Start.Pointer) &&
                    !ReferenceEquals(input.Pointer.Captured, link))
                    EndPress();
            };

            void EndPress()
            {
                if (press is not { } captured) return;
                press = null;
                captured.Top.RemoveHandler(PointerMovedEvent, ObserveMove);
                captured.Top.RemoveHandler(PointerReleasedEvent, ObserveRelease);
                captured.Top.RemoveHandler(PointerPressedEvent, ObserveNextPress);
                if (captured.Top is Window window)
                {
                    window.Deactivated -= InvalidateTop;
                    window.Closed -= InvalidateTop;
                }
                if (ReferenceEquals(captured.Start.Pointer.Captured, link))
                    captured.Start.Pointer.Capture(null);
            }

            async void ObserveRelease(object? sender, PointerReleasedEventArgs input)
            {
                if (press is not { } captured || !ReferenceEquals(captured.Start.Pointer, input.Pointer) ||
                    input.InitialPressMouseButton != MouseButton.Left)
                    return;

                var releasePoint = input.GetPosition(captured.Top);
                var delta = releasePoint - captured.Position;
                var tap = !ReferenceEquals(verifying, captured) && Math.Abs(delta.X) + Math.Abs(delta.Y) < 7 &&
                    Current(captured) && captured.Top.InputHitTest(releasePoint) is Visual releaseHit &&
                    (ReferenceEquals(releaseHit, link) || link.IsVisualAncestorOf(releaseHit));
                input.Handled = true;
                EndPress();
                if (tap && StillMounted(captured) && open is { } action) await action();
            }

            void ObserveNextPress(object? sender, PointerPressedEventArgs input)
            {
                if (!ReferenceEquals(press?.Start, input)) EndPress();
            }

            void InvalidateTop(object? sender, EventArgs args) => EndPress();

            async void ObserveMove(object? sender, PointerEventArgs input)
            {
                if (press is not { } captured || !ReferenceEquals(input.Pointer, captured.Start.Pointer)) return;
                if (!input.GetCurrentPoint(captured.Top).Properties.IsLeftButtonPressed || !Current(captured))
                {
                    EndPress();
                    return;
                }
                if (ReferenceEquals(verifying, captured)) return;
                var delta = input.GetPosition(captured.Top) - captured.Position;
                if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 7) return;

                verifying = captured;
                try
                {
                    var grant = captured.Grant;
                    var identity = await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(
                        grant.Path, grant.Root, [grant.Root], grant.Lifetime);
                    if (identity is null || !Current(captured)) return;
                    if (BeforeEditorCitationDragStorage is { } beforeStorage) await beforeStorage();
                    if (!Current(captured) ||
                        await captured.Top.StorageProvider.TryGetFileFromPathAsync(new Uri(grant.Path)) is not { } storage ||
                        !storage.Path.IsFile || !string.Equals(storage.Path.LocalPath, grant.Path, StringComparison.Ordinal))
                        return;
                    var rechecked = await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(
                        grant.Path, grant.Root, [grant.Root], grant.Lifetime);
                    if (!string.Equals(identity, rechecked, StringComparison.Ordinal) || !Current(captured)) return;

                    EndPress();
                    if (!StillMounted(captured)) return;
                    var transfer = new DataTransfer();
                    transfer.Add(DataTransferItem.CreateFile(storage));
                    if (EditorCitationDragTransport is { } transport)
                        await transport(captured.Start, transfer, DragDropEffects.Copy);
                    else
                        await DragDrop.DoDragDropAsync(captured.Start, transfer, DragDropEffects.Copy);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                    InvalidOperationException or NotSupportedException or OperationCanceledException)
                {
                    // A rejected or interrupted native drag must not open or transfer the citation.
                }
                finally
                {
                    if (ReferenceEquals(press, captured)) EndPress();
                    if (ReferenceEquals(verifying, captured)) verifying = null;
                }
            }

            bool Current(EditorFilePress candidate) => ReferenceEquals(press, candidate) &&
                ReferenceEquals(candidate.Start.Pointer.Captured, link) && StillMounted(candidate);
            bool StillMounted(EditorFilePress candidate) => ReferenceEquals(Workspace, candidate.Workspace) &&
                ReferenceEquals(TopLevel.GetTopLevel(link), candidate.Top) && ReferenceEquals(File, file) &&
                (candidate.Start.Pointer.Captured is not Visual capture ||
                    TopLevel.GetTopLevel(capture) is not { } captureTop || ReferenceEquals(captureTop, candidate.Top)) &&
                ReferenceEquals(editor.Body.Turn, editor.Turn) && link.IsEffectivelyEnabled &&
                link.IsEffectivelyVisible && candidate.Grant.Owns();
            link.AttachedToVisualTree += (_, _) =>
            {
                var workspace = Workspace;
                Func<Task>? action = null;
                action = workspace?.BindEditorCitation(editor.Turn, editor.Href, file,
                    () => ReferenceEquals(open, action) && ReferenceEquals(Workspace, workspace) &&
                        ReferenceEquals(editor.Body.Turn, editor.Turn) && ReferenceEquals(File, file) &&
                        link.IsEffectivelyVisible && link.IsEffectivelyEnabled, RawCodeSpelling is not null);
                open = action;
                link.IsEnabled = open is not null;
            };
            link.DetachedFromVisualTree += (_, _) =>
            {
                open = null;
                EndPress();
                suppressPointerClick = false;
                link.IsEnabled = false;
            };
            link.Click += async (_, args) =>
            {
                args.Handled = true;
                if (!suppressPointerClick && open is { } action) await action();
            };
            return link;
        }
        if (CitationOnly)
        {
            link.Name = "CodexCitationLink";
            AutomationProperties.SetName(link, TranscriptMarkdown.FileReferenceLabel(file));
            link.IsEnabled = false;
            MainWindowViewModel? workspace = null;
            string? threadId = null;
            link.AttachedToVisualTree += (_, _) =>
            {
                workspace = Workspace;
                threadId = workspace?.ActiveThread?.ThreadId;
                link.IsEnabled = threadId is not null && workspace?.CanOpenChatCitation(file) == true;
            };
            link.DetachedFromVisualTree += (_, _) =>
            {
                workspace = null;
                threadId = null;
                link.IsEnabled = false;
            };
            link.Click += (_, args) =>
            {
                args.Handled = true;
                if (workspace is { } owner && ReferenceEquals(Workspace, owner) && threadId is not null &&
                    owner.ActiveThread?.ThreadId == threadId && owner.CanOpenChatCitation(file))
                    OpenFile(file);
            };
            return link;
        }
        void PresentLabel()
        {
            var range = file.LineRange;
            var anchor = range is { Length: > 0 } ? (range[0] is 'L' or 'l' ? "#" + range : "#L" + range) : "";
            var parsed = MarkdownFileLinks.SplitFilePathPosition("", anchor);
            var siblings = this.FindAncestorOfType<MarkdownBody>()?.Turn?.Record.ReferencedFiles;
            var folders = siblings is { Count: > 1 }
                ? ParentLabels.GetValue(siblings, static files =>
                    MarkdownFileLinks.BuildFileLinkParentSuffixByPath(files.Select(item => item.FullPath)))
                : null;
            name.Text = MarkdownFileLinks.FileLinkLabel(new(
                string.IsNullOrEmpty(file.FullPath) ? file.FileName : file.FullPath, parsed.Line, file.Column, parsed.EndLine), folders);
            AutomationProperties.SetName(link, name.Text);
        }
        PresentLabel();
        link.AttachedToVisualTree += (_, _) => PresentLabel();
        var tip = new TextBlock
        {
            Classes = { "mono" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 490, FontSize = 11,
            Text = string.IsNullOrEmpty(file.FileSizeLabel) ? file.FullPath : $"{file.FullPath} · {file.FileSizeLabel}"
        };
        ToolTip.SetTip(link, tip);
        ToolTip.SetPlacement(link, PlacementMode.Top);
        ToolTip.SetShowDelay(link, 600);
        link.Click += (_, _) => OpenFile(file);
        link.ContextRequested += (_, args) =>
        {
            ToolTip.SetIsOpen(link, false);
            var menu = new ContextMenu();
            if (file.FileTypeBadge == "PNG")
                Add(menu, "预览媒体", () => OpenFile(file));
            Add(menu, "在首选编辑器中打开", () => ShowFileAction(file, "编辑器打开预览"));
            if (file.FileTypeBadge is "PNG" or "HTML")
                Add(menu, "在集成浏览器中打开", () =>
                {
                    if (Workspace is { } workspace)
                    {
                        workspace.PreviewAddress = new Uri(file.FullPath).AbsoluteUri;
                        workspace.RefreshPreviewCommand.Execute(null);
                        workspace.SelectInspectorTabCommand.Execute("Preview");
                    }
                });
            Add(menu, OperatingSystem.IsMacOS() ? "在 Finder 中显示" : "在文件管理器中显示",
                () => ShowFileAction(file, "文件位置预览"));
            // Copy is real. Editor and file-manager entries keep the prototype inside LiberCode.
            var relative = Path.GetRelativePath(DemoConversation.Root, file.FullPath);
            if (!relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && relative != "..")
                Add(menu, "复制相对路径", () => Copy(relative));
            Add(menu, "复制完整路径", () => Copy(file.FullPath));
            menu.Open(link);
            args.Handled = true;
        };
        return link;
    }

    private MainWindowViewModel? Workspace => TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel;

    private void OpenFile(InlineFileReference file)
    {
        if (Workspace is not { } workspace)
            return;
        workspace.ShowInspectorFeedback("");
        workspace.OpenFileInRightPanelCommand.Execute(file);
    }

    private void ShowFileAction(InlineFileReference file, string message)
    {
        OpenFile(file);
        Workspace?.ShowInspectorFeedback(message);
    }

    private static void Add(ContextMenu menu, string label, Action action)
    {
        var item = new MenuItem { Header = UiText.T(label) };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private async void Copy(string value)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(value);
    }
}
