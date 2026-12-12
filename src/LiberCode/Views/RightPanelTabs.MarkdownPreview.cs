using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using Avalonia.Interactivity;
using LiberCode.Controls;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private void ToggleInspectorMarkdownPreview(object? sender, RoutedEventArgs args)
    {
        if (InspectorMarkdownPreviewToggle.IsChecked == true) InspectorEditorFind.IsVisible = false;
        RefreshInspectorMarkdown(reset: false);
    }

    private void RefreshInspectorMarkdown(bool reset)
    {
        var workspace = _workspace;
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
        InspectorMarkdownHost.Child = preview && !large && workspace is not null
            ? new MarkdownBody
            {
                InertAttachment = true, EditLocalTask = workspace.CaptureInspectorTaskEdit(),
                SourceText = workspace.InspectorTextDraft
            }
            : null;
    }

    private CancellationTokenSource? _readingLargeMarkdown;

    private void WireReadOnlyMarkdown()
    {
        InspectorReadOnlyMarkdownRows.ItemTemplate = new FuncDataTemplate<ReadOnlyMarkdownPreview>((row, _) =>
            row is null ? null : row.Literal
                ? new SelectableTextBlock { Text = row.Source, TextWrapping = TextWrapping.Wrap, Classes = { "mono" } }
                : new MarkdownBody { InertAttachment = true, ReadOnlyLocalTasks = true, MinHeight = 18, SourceText = row.Source });
        DetachedFromVisualTree += (_, _) =>
        {
            if (InspectorReadOnlyMarkdown.IsVisible) CloseReadOnlyMarkdown();
        };
    }

    private void CloseReadOnlyMarkdown()
    {
        var pending = _readingLargeMarkdown;
        _readingLargeMarkdown = null;
        pending?.Cancel();
        InspectorMarkdownPreviewToggle.IsChecked = false;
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
                    InspectorReadOnlyMarkdownViewport.ScrollToHome();
                }
            }
        }
    }
}
