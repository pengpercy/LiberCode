using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private bool HasActiveSourceEditor =>
        _workspace is { IsFilesTab: true, IsInspectorTextEditing: true, ActiveInspectorFile: not null } &&
        InspectorTextEditor.IsEffectivelyVisible && InspectorTextEditor.IsEffectivelyEnabled;

    internal bool TryFocusInspectorEditorFind(Visual focused)
    {
        if (TryFocusRenderedMarkdownFind(focused) || TryFocusMarkdownSourceFind(focused)) return true;
        if (TryFocusPreviewFind(focused)) return true;
        if (!HasActiveSourceEditor ||
            !(focused == InspectorTextEditor || InspectorTextEditor.IsVisualAncestorOf(focused) ||
              focused == InspectorEditorFind || InspectorEditorFind.IsVisualAncestorOf(focused)))
            return false;

        InspectorEditorFind.IsVisible = true;
        if (InspectorEditorFind.Focus()) return true;
        InspectorEditorFind.IsVisible = false;
        return false;
    }

    private void FocusActiveInspectorEditor(object? sender, FocusChangedEventArgs args)
    {
        // Only a focus request for the panel itself transfers to the editor.
        // Focus on descendants (including the Find input and Files tree) remains intact.
        if (!ReferenceEquals(args.Source, this)) return;
        // The focus manager finishes updating its owner after raising this event.
        Dispatcher.UIThread.Post(() =>
        {
            if (IsFocused && HasActiveSourceEditor)
                InspectorTextEditor.Focus();
        }, DispatcherPriority.Input);
    }

    private void ResetInspectorEditorFind()
    {
        InspectorEditorFind.IsVisible = false;
        InspectorEditorFind.Text = string.Empty;
    }

    private void HandleInspectorEditorFindKey(object? sender, KeyEventArgs args)
    {
        if (!HasActiveSourceEditor || args.KeyModifiers != KeyModifiers.None) return;
        if (args.Key == Key.Escape)
        {
            InspectorEditorFind.IsVisible = false;
            InspectorTextEditor.Focus();
            args.Handled = true;
        }
        else if (args.Key == Key.Enter && InspectorEditorFind.Text is { Length: > 0 } query &&
                 InspectorTextEditor.Text is { Length: > 0 } text)
        {
            args.Handled = true;
            var start = Math.Clamp(Math.Max(InspectorTextEditor.SelectionEnd, InspectorTextEditor.CaretIndex), 0, text.Length);
            var index = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
            if (index < 0 && start > 0)
                index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return;
            InspectorTextEditor.Focus();
            InspectorTextEditor.SelectionStart = index;
            InspectorTextEditor.SelectionEnd = index + query.Length;
        }
    }
}
