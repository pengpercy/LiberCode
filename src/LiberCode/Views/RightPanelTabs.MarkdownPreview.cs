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
        var available = workspace?.CanPreviewInspectorMarkdown == true;
        if (reset || !available) InspectorMarkdownPreviewToggle.IsChecked = false;
        InspectorMarkdownPreviewToggle.IsVisible = available;
        var preview = available && InspectorMarkdownPreviewToggle.IsChecked == true;
        InspectorSourceHost.IsVisible = !preview && workspace?.IsInspectorTextEditing == true;
        InspectorMarkdownHost.IsVisible = preview;
        InspectorMarkdownHost.Child = preview && workspace is not null
            ? new MarkdownBody
            {
                InertAttachment = true, EditLocalTask = workspace.CaptureInspectorTaskEdit(),
                SourceText = workspace.InspectorTextDraft
            }
            : null;
    }
}
