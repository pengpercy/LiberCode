using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    internal bool OwnsProjectContentShortcutInput(TextBox source) =>
        ReferenceEquals(source, FileTreeSearchField) || ReferenceEquals(source, FilesContentSearchField);

    internal bool TryFocusOwnedProjectContentSearch(MainWindowViewModel workspace, TextBox source,
        Func<bool> surfaceAvailable)
    {
        if (workspace.CaptureProjectContentShortcutOwner() is not { } owns ||
            TopLevel.GetTopLevel(this) is not MainWindow window || !Current() ||
            !FilesContentSearchModeButton.IsEffectivelyVisible || !FilesContentSearchModeButton.IsEffectivelyEnabled)
            return false;

        bool Current() => surfaceAvailable() && owns() && ReferenceEquals(_workspace, workspace) &&
            ReferenceEquals(DataContext, workspace) && ReferenceEquals(TopLevel.GetTopLevel(this), window) &&
            IsEffectivelyVisible;

        var originalText = source.Text;
        var originalCaret = source.CaretIndex;
        var originalStart = source.SelectionStart;
        var originalEnd = source.SelectionEnd;
        static bool HasPreedit(TextBox field) => field.GetVisualDescendants().OfType<TextPresenter>()
            .Any(presenter => presenter.PreeditText is { Length: > 0 });
        bool SourceUnchanged() => source.Text == originalText && source.CaretIndex == originalCaret &&
            source.SelectionStart == originalStart && source.SelectionEnd == originalEnd && !HasPreedit(source);
        bool OwnsSource() => SourceUnchanged() && source.IsFocused && source.IsEffectivelyVisible &&
            source.IsEffectivelyEnabled && ReferenceEquals(window.FocusManager?.GetFocusedElement(), source);
        bool CanFocus()
        {
            var focused = window.FocusManager?.GetFocusedElement();
            return Current() && workspace.IsFileContentSearchMode && SourceUnchanged() &&
                !HasPreedit(FilesContentSearchField) &&
                (focused is null || ReferenceEquals(focused, source) ||
                    ReferenceEquals(focused, FilesContentSearchField));
        }

        // A fresh shortcut starts with an empty query. Clear a hidden previous
        // query before enabling the existing mode, so it cannot start a scan.
        // A repeat in active mode only focuses.
        if (!workspace.IsFileContentSearchMode)
        {
            workspace.FileContentSearchQuery = "";
            // A synchronous property/binding observer may have restored the
            // hidden query, changed mode, composition, source or ownership.
            if (!Current() || workspace.IsFileContentSearchMode ||
                workspace.FileContentSearchQuery != "" || !OwnsSource()) return false;
            workspace.IsFileContentSearchMode = true;
        }

        bool Focus() => CanFocus() &&
            FilesContentSearchField.IsEffectivelyVisible && FilesContentSearchField.IsEffectivelyEnabled &&
            FilesContentSearchField.Focus();
        if (CanFocus() && !Focus())
        {
            // A binding/layout pass can reveal the field after the mode change.
            // Never steal focus from a newer input or retired owner.
            Dispatcher.UIThread.Post(() =>
            {
                Focus();
            }, DispatcherPriority.Input);
        }
        return true;
    }
}
