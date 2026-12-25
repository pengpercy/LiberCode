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

    internal TextBox? FocusedInspectorFileInput(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (!ReferenceEquals(_workspace, workspace) || !ReferenceEquals(DataContext, workspace) ||
            workspace is not { IsRightPanelOpen: true, IsFilesTab: true, IsFileViewerVisible: true, ActiveInspectorFile: not null } ||
            !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not MainWindow { IsActive: true } host ||
            host.FocusManager?.GetFocusedElement() is not TextBox { IsFocused: true, IsEffectivelyVisible: true,
                IsEffectivelyEnabled: true } input || !this.IsVisualAncestorOf(input) ||
            args.Source is not Visual source || !(ReferenceEquals(source, input) || input.IsVisualAncestorOf(source)))
            return null;

        // These are the exact currently mounted local source/editor Find
        // controls, not every text box or command in the inspector.
        return ReferenceEquals(input, InspectorTextEditor) || ReferenceEquals(input, InspectorEditorFind) ||
            ReferenceEquals(input, InspectorSourceFind) || ReferenceEquals(input, InspectorMarkdownFind)
            ? input : null;
    }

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
