using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace LiberCode.Controls;

public sealed class AgentRunButton : Button
{
    private static readonly KeyModifiers MainPaneModifier =
        OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private (IPointer Pointer, object? Row, bool Invalidated)? _modifiedPress;

    internal enum ClickIntent { Ordinary, MainPane, Cancelled }

    internal ClickIntent CurrentClickIntent { get; private set; }

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
            _modifiedPress = !e.Handled && e.Pointer.Type == PointerType.Mouse &&
                e.KeyModifiers == MainPaneModifier ? (e.Pointer, DataContext, false) : null;
        base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        var press = _modifiedPress;
        _modifiedPress = null;
        // Let the Button release its pressed state, but a modified gesture
        // that lost its modifier or its row must not degrade into a side click.
        // Click is synchronous, so the intent cannot leak to a later keypress.
        CurrentClickIntent = press is not { } start ? ClickIntent.Ordinary :
            !e.Handled && !start.Invalidated && ReferenceEquals(start.Pointer, e.Pointer) && ReferenceEquals(start.Row, DataContext) &&
            e.InitialPressMouseButton == MouseButton.Left && e.KeyModifiers == MainPaneModifier
                ? ClickIntent.MainPane : ClickIntent.Cancelled;
        try { base.OnPointerReleased(e); }
        finally { CurrentClickIntent = ClickIntent.Ordinary; }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataContextProperty && _modifiedPress is { } press)
            _modifiedPress = (press.Pointer, press.Row, true);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _modifiedPress = null;
        base.OnPointerCaptureLost(e);
    }
}
