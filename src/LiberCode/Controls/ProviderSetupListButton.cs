using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.Controls;

public sealed class ProviderSetupListButton : Button
{
    private sealed record Gesture(MainWindow Window, Composer Composer, MainWindowViewModel Workspace,
        ComposerProviderStatusNotice Notice, IPointer? Pointer, Key? Key);
    private Gesture? _gesture;
    private Key? _heldKey;
    protected override Type StyleKeyOverride => typeof(Button);

    private Gesture? Capture(IPointer? pointer, Key? key)
    {
        if (DataContext is not ComposerProviderStatusNotice notice || TopLevel.GetTopLevel(this) is not MainWindow window ||
            this.FindAncestorOfType<Composer>() is not { } composer || composer.DataContext is not MainWindowViewModel workspace)
            return null;
        var gesture = new Gesture(window, composer, workspace, notice, pointer, key);
        return Owns(gesture) ? gesture : null;
    }

    private bool Owns(Gesture gesture) => IsEffectivelyVisible && IsEffectivelyEnabled && this.IsAttachedToVisualTree() &&
        gesture.Window.IsVisible && gesture.Window.IsActive && ReferenceEquals(TopLevel.GetTopLevel(this), gesture.Window) &&
        ReferenceEquals(gesture.Window.DataContext, gesture.Workspace) && ReferenceEquals(gesture.Composer.DataContext, gesture.Workspace) &&
        ReferenceEquals(gesture.Window.FindControl<Composer>("ChatComposer"), gesture.Composer) &&
        gesture.Composer.IsVisualAncestorOf(this) && ReferenceEquals(DataContext, gesture.Notice) &&
        gesture.Workspace.OwnsComposerProviderSetup(gesture.Notice);

    private bool Hits(Gesture gesture, PointerEventArgs e) =>
        gesture.Window.InputHitTest(e.GetPosition(gesture.Window)) is Visual hit &&
        (ReferenceEquals(hit, this) || this.IsVisualAncestorOf(hit));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Retire();
        if (e.Handled || e.Pointer.Type != PointerType.Mouse || e.KeyModifiers != KeyModifiers.None || e.ClickCount != 1 ||
            e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            Capture(e.Pointer, null) is not { } gesture || !Hits(gesture, e)) return;
        e.Handled = true;
        Focus();
        if (!Owns(gesture)) return;
        _gesture = gesture;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_gesture is not { Pointer: { } pointer } gesture || !ReferenceEquals(pointer, e.Pointer)) return;
        var activate = !e.Handled && ReferenceEquals(pointer.Captured, this) && e.KeyModifiers == KeyModifiers.None &&
            e.InitialPressMouseButton == MouseButton.Left && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            Owns(gesture) && Hits(gesture, e);
        Retire();
        e.Handled = true;
        if (activate && Owns(gesture)) gesture.Workspace.OpenOwnedComposerProviderSetup(gesture.Notice, () => Owns(gesture));
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (ReferenceEquals(_gesture?.Pointer, e.Pointer)) _gesture = null;
        base.OnPointerCaptureLost(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space)) { base.OnKeyDown(e); return; }
        if (e.Handled) return;
        e.Handled = true;
        if (_heldKey is not null) return;
        _heldKey = e.Key;
        Retire();
        if (IsFocused && e.KeyModifiers == KeyModifiers.None) _gesture = Capture(null, e.Key);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (_heldKey != e.Key) { base.OnKeyUp(e); return; }
        _heldKey = null;
        var gesture = _gesture;
        Retire();
        e.Handled = true;
        if (gesture is { Pointer: null } && gesture.Key == e.Key && IsFocused && e.KeyModifiers == KeyModifiers.None && Owns(gesture))
            gesture.Workspace.OpenOwnedComposerProviderSetup(gesture.Notice, () => Owns(gesture));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataContextProperty || change.Property == IsVisibleProperty || change.Property == IsEnabledProperty ||
            change.Property == IsFocusedProperty && !IsFocused) Retire();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Retire();
        _heldKey = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void Retire()
    {
        var old = _gesture;
        _gesture = null;
        if (old?.Pointer is { } pointer && ReferenceEquals(pointer.Captured, this)) pointer.Capture(null);
    }
}
