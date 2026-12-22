using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace LiberCode.Controls;

public sealed class AgentRunButton : Button
{
    private static readonly KeyModifiers MainPaneModifier =
        OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private (IPointer Pointer, object? Row, bool Invalidated)? _modifiedPress;
    private (IPointer Pointer, object Row)? _middlePress;

    public event EventHandler<RoutedEventArgs>? MainPaneRequested;

    internal enum ClickIntent { Ordinary, MainPane, Cancelled }

    internal ClickIntent CurrentClickIntent { get; private set; }

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed &&
            !e.Handled && e.Pointer.Type == PointerType.Mouse && e.KeyModifiers == KeyModifiers.None &&
            !properties.IsLeftButtonPressed && !properties.IsRightButtonPressed &&
            IsEffectivelyVisible && IsEffectivelyEnabled && DataContext is { } row)
        {
            CancelMiddlePress();
            _middlePress = (e.Pointer, row);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (_middlePress is not null) CancelMiddlePress();
        if (properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
            _modifiedPress = !e.Handled && e.Pointer.Type == PointerType.Mouse &&
                e.KeyModifiers == MainPaneModifier ? (e.Pointer, DataContext, false) : null;
        base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_middlePress is { } middle && ReferenceEquals(middle.Pointer, e.Pointer) &&
            e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonReleased)
        {
            var activate = !e.Handled && e.InitialPressMouseButton == MouseButton.Middle &&
                ReferenceEquals(e.Pointer.Captured, this) && ReferenceEquals(middle.Row, DataContext) &&
                e.KeyModifiers == KeyModifiers.None && IsEffectivelyVisible && IsEffectivelyEnabled &&
                new Rect(Bounds.Size).Contains(e.GetPosition(this)) &&
                TopLevel.GetTopLevel(this) is Window { IsActive: true } top &&
                top.InputHitTest(e.GetPosition(top)) is Visual hit &&
                (ReferenceEquals(hit, this) || this.IsVisualAncestorOf(hit));
            CancelMiddlePress();
            e.Handled = true;
            if (activate) MainPaneRequested?.Invoke(this, new RoutedEventArgs());
            return;
        }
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
        if (change.Property != DataContextProperty) return;
        CancelMiddlePress();
        if (_modifiedPress is { } press) _modifiedPress = (press.Pointer, press.Row, true);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _modifiedPress = null;
        _middlePress = null;
        base.OnPointerCaptureLost(e);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelMiddlePress();
        base.OnDetachedFromVisualTree(e);
    }

    private void CancelMiddlePress()
    {
        var old = _middlePress;
        _middlePress = null;
        if (old is { } pressed && ReferenceEquals(pressed.Pointer.Captured, this)) pressed.Pointer.Capture(null);
    }
}
