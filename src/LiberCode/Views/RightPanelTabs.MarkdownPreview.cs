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

    private sealed record LocalInlineMathClaim(MainWindowViewModel Workspace, InlineFileReference File,
        string? Context, long ComposerVisit, (CancellationToken Visit, long File) Scope, string Source);
    private LocalInlineMathClaim? _localInlineMathClaim;

    private bool OwnsLocalInlineMathClaim(MainWindowViewModel? workspace) =>
        _localInlineMathClaim is { } claim && ReferenceEquals(claim.Workspace, workspace) &&
        workspace is not null && ReferenceEquals(claim.File, workspace.ActiveInspectorFile) &&
        claim.Context == workspace.ComposerContextId && claim.ComposerVisit == workspace.ComposerDraftVisit &&
        workspace.InspectorTaskScope == claim.Scope &&
        !claim.Scope.Visit.IsCancellationRequested && claim.Source == workspace.InspectorTextDraft &&
        workspace.CanPreviewInspectorMarkdown && workspace.IsFilesTab &&
        workspace.IsRightPanelOpen && workspace.IsFileViewerVisible;

    private void ObserveLocalInlineMathOwnerChange(string? property)
    {
        if (property is not (nameof(MainWindowViewModel.ActiveInspectorFile) or
            nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject) or
            nameof(MainWindowViewModel.ComposerDraftVisit) or nameof(MainWindowViewModel.IsInspectorTextEditing) or
            nameof(MainWindowViewModel.InspectorTextDraft) or nameof(MainWindowViewModel.CanPreviewInspectorMarkdown) or
            nameof(MainWindowViewModel.IsInspectorTextWriteLocked) or nameof(MainWindowViewModel.IsSavingInspectorText) or
            nameof(MainWindowViewModel.IsFilesTab) or nameof(MainWindowViewModel.ActiveRightPanelTab) or
            nameof(MainWindowViewModel.IsRightPanelOpen) or nameof(MainWindowViewModel.IsFileViewerVisible))) return;
        // Retire a lease at the transition itself, before the ordinary preview
        // handler may defer its rebuild. A hide/return or source ABA must not
        // resurrect the original opt-in even when the exact body was retained.
        if (_localInlineMathClaim is not null && !OwnsLocalInlineMathClaim(_workspace))
        {
            _localInlineMathClaim = null;
            InspectorLocalInlineMathToggle.IsChecked = false;
        }
        QueueRetiredLocalInlineMathRefresh();
    }

    private void QueueRetiredLocalInlineMathRefresh()
    {
        if (_localInlineMathClaim is not null || _workspace is not { } owner ||
            InspectorMarkdownHost.Child is not MarkdownBody { EnableOwnedLocalInlineMath: true } previous) return;
        Dispatcher.UIThread.Post(() =>
        {
            // Let ordinary source/visibility bindings finish first. Rebuild
            // only a still-retained ON body at the exact same raw source;
            // an unrelated or newly opted-in replacement is never touched.
            if (_localInlineMathClaim is null && ReferenceEquals(owner, _workspace) &&
                ReferenceEquals(previous, InspectorMarkdownHost.Child) && previous.IsAttachedToVisualTree() &&
                this.IsAttachedToVisualTree() && InspectorMarkdownHost.IsEffectivelyVisible &&
                InspectorMarkdownPreviewToggle.IsChecked == true &&
                owner is { IsFilesTab: true, IsRightPanelOpen: true, IsFileViewerVisible: true,
                    CanPreviewInspectorMarkdown: true, InspectorTaskScope: not null } &&
                previous.SourceText == owner.InspectorTextDraft)
                RefreshInspectorMarkdown(reset: false);
        }, DispatcherPriority.Loaded);
    }

    private void ToggleInspectorLocalInlineMath(object? sender, RoutedEventArgs args)
    {
        // Only the visible actual preview control can opt in. No stored
        // preference or cross-document inheritance is implied by this action.
        if (ReferenceEquals(sender, InspectorLocalInlineMathToggle) &&
            InspectorLocalInlineMathToggle.IsEffectivelyVisible && InspectorLocalInlineMathToggle.IsEffectivelyEnabled &&
            InspectorMarkdownPreviewToggle.IsChecked == true && InspectorMarkdownHost.IsEffectivelyVisible &&
            InspectorMarkdownHost.Child is MarkdownBody body &&
            body.OwnsLocalFootnotePreview?.Invoke() == true &&
            _workspace is { CanPreviewInspectorMarkdown: true, IsFilesTab: true,
                ActiveInspectorFile: { } file, InspectorTaskScope: { } scope } workspace &&
            !scope.Visit.IsCancellationRequested && body.SourceText == workspace.InspectorTextDraft)
            _localInlineMathClaim = InspectorLocalInlineMathToggle.IsChecked == true
                ? new(workspace, file, workspace.ComposerContextId, workspace.ComposerDraftVisit,
                    scope, workspace.InspectorTextDraft) : null;
        else _localInlineMathClaim = null;
        RefreshInspectorMarkdown(reset: false);
    }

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
        var mathAvailable = preview && !large && workspace is
            { CanPreviewInspectorMarkdown: true, IsFilesTab: true, IsRightPanelOpen: true,
                IsFileViewerVisible: true, InspectorTaskScope: not null };
        if (reset || !mathAvailable || !OwnsLocalInlineMathClaim(workspace)) _localInlineMathClaim = null;
        InspectorLocalInlineMathToggle.IsVisible = mathAvailable;
        InspectorLocalInlineMathToggle.IsChecked = _localInlineMathClaim is not null;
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
        var inlineMathClaim = OwnsLocalInlineMathClaim(workspace) ? _localInlineMathClaim : null;
        MarkdownBody? exactBody = null;
        var body = new MarkdownBody
        {
            OwnsLocalFootnotePreview = () => exactBody is not null && ReferenceEquals(InspectorMarkdownHost.Child, exactBody) &&
                InspectorMarkdownHost.IsEffectivelyVisible && InspectorMarkdownPreviewToggle.IsChecked == true &&
                ReferenceEquals(workspace, _workspace) && ReferenceEquals(file, workspace.ActiveInspectorFile) &&
                context == workspace.ComposerContextId && visit is not null &&
                visit == workspace.InspectorTaskScope &&
                string.Equals(source, workspace.InspectorTextDraft, StringComparison.Ordinal) &&
                (inlineMathClaim is null || ReferenceEquals(_localInlineMathClaim, inlineMathClaim) &&
                    OwnsLocalInlineMathClaim(workspace)),
            InertAttachment = true, EnableLocalPassiveReferences = true,
            EnableOwnedLocalInlineMath = inlineMathClaim is not null, EditLocalTask = workspace.CaptureInspectorTaskEdit(),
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
            QueueRetiredLocalInlineMathRefresh();
            if (_workspace is { AutoRenderLargeMarkdown: true, CanPreviewLargeMarkdown: true })
                RefreshInspectorMarkdown(reset: true);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _localInlineMathClaim = null;
            InspectorLocalInlineMathToggle.IsChecked = false;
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
