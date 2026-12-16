using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace LiberCode.Controls;

// The containing prose still owns a single layout slot and its complete
// literal label. A gesture that starts inside this text has a distinct,
// literal-only selection; it never becomes a Markdown block or find target.
internal sealed class InlineCodeSelection(FindTextBlock paragraph) : SelectableTextBlock
{
    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    internal static bool OwnsInput(object? source) => source is Visual visual &&
        visual.GetSelfAndVisualAncestors().OfType<InlineCodeSelection>().Any();

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse ||
            e.KeyModifiers != KeyModifiers.None ||
            e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            !IsEffectivelyVisible || !this.IsAttachedToVisualTree() ||
            !ReferenceEquals(TopLevel.GetTopLevel(this), TopLevel.GetTopLevel(paragraph)) ||
            !Focus(NavigationMethod.Pointer)) return;

        paragraph.SelectionOwner?.ClearBlockSelection();
        paragraph.ClearSelection();
        base.OnPointerPressed(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Application.Current?.PlatformSettings?.HotkeyConfiguration.Copy.Any(gesture => gesture.Matches(e)) != true)
        {
            base.OnKeyDown(e);
            return;
        }
        if (!IsFocused || !IsEffectivelyVisible || !this.IsAttachedToVisualTree() ||
            TopLevel.GetTopLevel(this) is not { Clipboard: { } clipboard } owner ||
            !ReferenceEquals(owner, TopLevel.GetTopLevel(paragraph))) return;
        e.Handled = true;
        if (SelectedText is { Length: > 0 } selected)
            _ = WindowClipboardWrites.TryCopyTextAsync(owner, clipboard, selected);
    }
}
