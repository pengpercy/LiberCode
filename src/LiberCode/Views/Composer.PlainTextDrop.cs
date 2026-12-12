using Avalonia;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private long? _textDragVisit;

    private void HandlePlainTextDrag(DragEventArgs args, bool dropping)
    {
        if (args.Handled || !args.DataTransfer.Formats.SequenceEqual([DataFormat.Text])) return;

        // A drag may outlive the draft under the pointer. Do not read the
        // source on hover or turn a Move into a deletion at the source.
        var visit = _textDragVisit ?? _draftUndoScopeRevision;
        _textDragVisit = dropping ? null : visit;
        var mayCopy = (args.DragEffects & DragDropEffects.Copy) != 0;
        args.Handled = true;
        args.DragEffects = DragDropEffects.None;
        if (!mayCopy || visit != _draftUndoScopeRevision ||
            DataContext is not MainWindowViewModel { IsAttachmentImporting: false, IsBrowsingComposerHistory: false } workspace ||
            workspace.ComposerContextId is not { Length: > 0 } context || !CanApplyStructuredEdit() ||
            !MessageInput.IsEffectivelyEnabled || !MessageInput.IsEffectivelyVisible ||
            !new Rect(MessageInput.Bounds.Size).Contains(args.GetPosition(MessageInput))) return;

        if (!dropping)
        {
            args.DragEffects = DragDropEffects.Copy;
            return;
        }

        if (MessageInput.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is not { } presenter) return;
        var revision = _structuredEditRevision;
        var point = args.GetPosition(presenter);
        var text = MessageInput.Text ?? "";
        var at = Math.Clamp(presenter.TextLayout.HitTestPoint(point).TextPosition, 0, text.Length);
        string? value;
        try
        {
            if (args.DataTransfer.Items.Count() != 1) return;
            value = args.DataTransfer.TryGetText();
        }
        catch (Exception error) when (IsAttachmentError(error) ||
            error is OperationCanceledException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
        {
            return;
        }
        if (string.IsNullOrEmpty(value) || value.Length > ComposerSubmissionValidator.ProviderTurnLimit ||
            value.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t'))) return;
        var literal = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if ((long)text.Length + literal.Length > ComposerSubmissionValidator.ProviderTurnLimit ||
            !this.IsAttachedToVisualTree() || !ReferenceEquals(DataContext, workspace) || workspace.ComposerContextId != context ||
            visit != _draftUndoScopeRevision || revision != _structuredEditRevision || !CanApplyStructuredEdit()) return;

        var end = at + literal.Length;
        ApplyMarkdownEdit(at, at, literal, end, end);
        args.DragEffects = DragDropEffects.Copy;
    }
}
