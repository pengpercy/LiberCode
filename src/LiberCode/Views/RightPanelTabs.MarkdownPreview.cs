using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using Avalonia.Interactivity;
using LiberCode.Controls;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private MainWindowViewModel? _autoMarkdownOwner;
    private InlineFileReference? _autoMarkdownFile;
    private string? _autoMarkdownContext;
    private bool _autoMarkdownConsumed;
    private long _autoMarkdownRevision;

    private void ObserveAutoMarkdownSource(MainWindowViewModel? workspace)
    {
        var file = workspace?.ActiveInspectorFile;
        var context = workspace?.ComposerContextId;
        if (ReferenceEquals(_autoMarkdownOwner, workspace) && ReferenceEquals(_autoMarkdownFile, file) &&
            _autoMarkdownContext == context) return;
        _autoMarkdownOwner = workspace;
        _autoMarkdownFile = file;
        _autoMarkdownContext = context;
        _autoMarkdownConsumed = false;
        ++_autoMarkdownRevision;
    }

    private void QueueAutoMarkdownPreview(MainWindowViewModel workspace)
    {
        if (_autoMarkdownConsumed || !workspace.AutoRenderLargeMarkdown ||
            workspace.ActiveInspectorFile is not { Column: null } file || !string.IsNullOrEmpty(file.LineRange)) return;
        var context = workspace.ComposerContextId;
        var revision = ++_autoMarkdownRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _autoMarkdownRevision || _autoMarkdownConsumed || !this.IsAttachedToVisualTree() ||
                !IsEffectivelyVisible || !ReferenceEquals(workspace, _workspace) ||
                !ReferenceEquals(file, workspace.ActiveInspectorFile) || workspace.ComposerContextId != context ||
                !workspace.AutoRenderLargeMarkdown || !workspace.CanPreviewLargeMarkdown ||
                !InspectorMarkdownPreviewToggle.IsEffectivelyVisible || InspectorMarkdownPreviewToggle.IsChecked == true) return;
            _autoMarkdownConsumed = true;
            InspectorMarkdownPreviewToggle.IsChecked = true;
            RefreshInspectorMarkdown(reset: false);
        }, DispatcherPriority.Loaded);
    }

    private void ToggleInspectorMarkdownPreview(object? sender, RoutedEventArgs args)
    {
        ObserveAutoMarkdownSource(_workspace);
        if (_workspace?.CanPreviewLargeMarkdown == true)
        {
            _autoMarkdownConsumed = true;
            ++_autoMarkdownRevision;
        }
        if (InspectorMarkdownPreviewToggle.IsChecked == true) InspectorEditorFind.IsVisible = false;
        RefreshInspectorMarkdown(reset: false);
    }

    private (CancellationToken Visit, long File)? _previewTaskScope;

    private void RefreshInspectorMarkdown(bool reset)
    {
        if (!reset && InspectorMarkdownHost.Child is MarkdownBody { ApplyingLocalTask: true } applying)
        {
            // Do not move a button during its own routed Click. The draft already
            // changed synchronously; its old callback no longer owns this revision.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(InspectorMarkdownHost.Child, applying)) RefreshInspectorMarkdown(reset: false);
            });
            return;
        }
        var workspace = _workspace;
        ObserveAutoMarkdownSource(workspace);
        var large = workspace?.CanPreviewLargeMarkdown == true;
        var available = large || workspace?.CanPreviewInspectorMarkdown == true;
        if (reset || !available) InspectorMarkdownPreviewToggle.IsChecked = false;
        InspectorMarkdownPreviewToggle.IsVisible = available;
        var preview = available && InspectorMarkdownPreviewToggle.IsChecked == true;
        InspectorSourceHost.IsVisible = !preview && workspace?.IsInspectorTextEditing == true;
        var readOnly = preview && large;
        if (readOnly && !InspectorReadOnlyMarkdown.IsVisible && workspace is not null)
            _ = ShowReadOnlyMarkdownAsync(workspace);
        else if (!readOnly && InspectorReadOnlyMarkdown.IsVisible)
            CloseReadOnlyMarkdown();
        InspectorMarkdownHost.IsVisible = preview && !large;
        var body = preview && !large && workspace is not null ? CreateLocalMarkdownBody(workspace) : null;
        var scope = body is null ? null : workspace?.InspectorTaskScope;
        if (!reset && body is not null && scope is not null && scope == _previewTaskScope &&
            InspectorMarkdownHost.Child is MarkdownBody previous)
            body.AdoptUnchangedTasks(previous);
        _previewTaskScope = scope;
        InspectorMarkdownHost.Child = body;
        RefreshMarkdownHeadingNavigation();
        if (reset && large && workspace is not null) QueueAutoMarkdownPreview(workspace);
    }

    private MarkdownBody CreateLocalMarkdownBody(MainWindowViewModel workspace)
    {
        var read = workspace.CaptureMarkdownImageReader();
        var slots = new List<(string Target, Image View)>();
        Image? Reserve(string target)
        {
            if (read is null || slots.Count >= 8) return null;
            var view = new Image
            {
                IsVisible = false, IsHitTestVisible = false, Stretch = Stretch.Uniform,
                MaxWidth = 420, MaxHeight = 350, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left
            };
            slots.Add((target, view));
            return view;
        }

        var file = workspace.ActiveInspectorFile;
        var visit = workspace.InspectorTaskScope;
        var context = workspace.ComposerContextId;
        var source = workspace.InspectorTextDraft;
        MarkdownBody? exactBody = null;
        var body = new MarkdownBody
        {
            OwnsLocalFootnotePreview = () => exactBody is not null && ReferenceEquals(InspectorMarkdownHost.Child, exactBody) &&
                InspectorMarkdownHost.IsEffectivelyVisible && InspectorMarkdownPreviewToggle.IsChecked == true &&
                ReferenceEquals(workspace, _workspace) && ReferenceEquals(file, workspace.ActiveInspectorFile) &&
                context == workspace.ComposerContextId && visit is not null &&
                visit == workspace.InspectorTaskScope &&
                string.Equals(source, workspace.InspectorTextDraft, StringComparison.Ordinal),
            InertAttachment = true, EnableLocalPassiveReferences = true, EditLocalTask = workspace.CaptureInspectorTaskEdit(),
            LocalFilesListDirection = true, WrapLocalFileTableText = true, LocalImageSlot = Reserve, SourceText = source
        };
        exactBody = body;
        if (read is null || slots.Count == 0) return body;

        // Serial reads bound the amount being decoded at once. No chat cache, file actions or links.
        CancellationTokenSource? pending = null;
        body.AttachedToVisualTree += async (_, _) =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            pending = deadline;
            try
            {
                foreach (var (target, view) in slots)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    if (await read(target, deadline.Token) is not { } image) continue;
                    if (deadline.IsCancellationRequested || !ReferenceEquals(pending, deadline))
                    {
                        image.Dispose();
                        return;
                    }
                    view.Source = image;
                    view.IsVisible = true;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException
                or ArgumentException or InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
            {
                // Captions remain visible if this visit ends or a preview is unavailable.
            }
            finally { if (ReferenceEquals(pending, deadline)) pending = null; }
        };
        body.DetachedFromVisualTree += (_, _) =>
        {
            pending?.Cancel();
            pending = null;
            foreach (var (_, view) in slots)
            {
                var old = view.Source as IDisposable;
                view.Source = null;
                view.IsVisible = false;
                old?.Dispose();
            }
        };
        return body;
    }

    private CancellationTokenSource? _readingLargeMarkdown;

    private void WireReadOnlyMarkdown()
    {
        WireMarkdownSourceFind();
        WireReadOnlyMarkdownSelection();
        InspectorReadOnlyMarkdownRows.ItemTemplate = new FuncDataTemplate<ReadOnlyMarkdownPreview>((row, _) =>
            row is null ? null : row.Literal
                ? new SelectableTextBlock { Text = row.Source, TextWrapping = TextWrapping.Wrap, Classes = { "mono" } }
                : new MarkdownBody
                {
                    InertAttachment = true, ReadOnlyLocalTasks = true, LocalFilesListDirection = true,
                    WrapLocalFileTableText = true, MinHeight = 18, SourceText = row.Source
                });
        AttachedToVisualTree += (_, _) =>
        {
            if (_workspace is { AutoRenderLargeMarkdown: true, CanPreviewLargeMarkdown: true })
                RefreshInspectorMarkdown(reset: true);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            ++_autoMarkdownRevision;
            if (InspectorReadOnlyMarkdown.IsVisible) CloseReadOnlyMarkdown();
        };
    }

    private void CloseReadOnlyMarkdown()
    {
        var pending = _readingLargeMarkdown;
        _readingLargeMarkdown = null;
        pending?.Cancel();
        InspectorMarkdownPreviewToggle.IsChecked = false;
        ClearMarkdownSourceFind();
        ClearWholeMarkdownSelection();
        InspectorMarkdownSourceFindButton.IsVisible = false;
        InspectorReadOnlyMarkdownRows.ItemsSource = null;
        InspectorReadOnlyMarkdown.IsVisible = false;
        InspectorFileViewport.IsVisible = true;
    }

    private async Task ShowReadOnlyMarkdownAsync(MainWindowViewModel workspace)
    {
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        _readingLargeMarkdown = request;
        InspectorFileViewport.IsVisible = false;
        InspectorReadOnlyMarkdown.IsVisible = true;
        InspectorReadOnlyMarkdownStatus.Text = UiText.IsEnglish ? "Loading full preview…" : "正在加载完整预览…";
        IReadOnlyList<ReadOnlyMarkdownPreview>? sections = null;
        try
        {
            sections = await workspace.ReadLargeMarkdownAsync(request.Token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException
            or ArgumentException or InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            // Remain read-only; never fall back to an editable truncated snapshot.
        }
        finally
        {
            if (ReferenceEquals(_readingLargeMarkdown, request))
            {
                _readingLargeMarkdown = null;
                if (request.IsCancellationRequested || sections is not { Count: > 0 } ||
                    !ReferenceEquals(workspace, _workspace) || !workspace.CanPreviewLargeMarkdown)
                    InspectorReadOnlyMarkdownStatus.Text = UiText.T("无法读取当前项目文件");
                else
                {
                    InspectorReadOnlyMarkdownStatus.Text = UiText.IsEnglish ? "Read-only preview" : "只读预览";
                    InspectorReadOnlyMarkdownRows.ItemsSource = sections;
                    InspectorMarkdownSourceFindButton.IsVisible = true;
                    InspectorReadOnlyMarkdownViewport.ScrollToHome();
                }
            }
        }
    }
}
