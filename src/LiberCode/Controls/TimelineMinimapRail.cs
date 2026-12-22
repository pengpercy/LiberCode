using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed class TimelineMinimapRail : Control
{
    internal const double ItemSpacing = 8;
    private const double MinimumMarkSpacing = 5;
    // Matches the width of the left-aligned step buttons in MessagesTimeline.axaml.
    private const double StepButtonWidth = 22;

    public static readonly DirectProperty<TimelineMinimapRail, ChatTurnViewModel?> PreviewTurnProperty =
        AvaloniaProperty.RegisterDirect<TimelineMinimapRail, ChatTurnViewModel?>(nameof(PreviewTurn), rail => rail.PreviewTurn);

    public static readonly StyledProperty<IBrush?> MarkBrushProperty =
        AvaloniaProperty.Register<TimelineMinimapRail, IBrush?>(nameof(MarkBrush));

    private IReadOnlyList<ChatTurnViewModel> _turns = [];
    private int _current = -1;
    private int _firstVisible = -1;
    private int _lastVisible = -1;
    private int? _pointerIndex;
    private int? _keyboardIndex;
    private bool _keyboardOwnsTooltip;
    private ChatTurnViewModel? _previewTurn;
    private IPointer? _pressedPointer;
    private ChatTurnViewModel? _pressedTurn;

    static TimelineMinimapRail() => AffectsRender<TimelineMinimapRail>(MarkBrushProperty);

    public ChatTurnViewModel? PreviewTurn => _previewTurn;
    public IBrush? MarkBrush
    {
        get => GetValue(MarkBrushProperty);
        set => SetValue(MarkBrushProperty, value);
    }
    internal int MarkCount => Math.Min(_turns.Count, Math.Max(2, (int)Math.Floor(RailHeight / MinimumMarkSpacing) + 1));
    private double RailHeight => Math.Max(0, Bounds.Height - 2);
    private int? ActiveIndex => _pointerIndex ?? _keyboardIndex;
    internal event Action<int>? TurnSelected;

    internal void DismissPointerTooltipOnScroll()
    {
        if (!_keyboardOwnsTooltip && ToolTip.GetIsOpen(this))
            ToolTip.SetIsOpen(this, false);
    }

    internal void ResetInteraction()
    {
        _keyboardOwnsTooltip = false;
        _pointerIndex = null;
        _keyboardIndex = null;
        _pressedPointer = null;
        _pressedTurn = null;
        ToolTip.SetIsOpen(this, false);
        UpdatePreview();
    }

    internal void SetTurns(IReadOnlyList<ChatTurnViewModel> turns)
    {
        var pointer = TurnAt(_pointerIndex);
        var focused = TurnAt(_keyboardIndex);
        _turns = turns;
        _pointerIndex = IndexOf(pointer);
        _keyboardIndex = IndexOf(focused);
        SetViewport(-1, -1, -1);
        UpdatePreview();
        InvalidateVisual();
    }

    private ChatTurnViewModel? TurnAt(int? index) =>
        index is { } i && i >= 0 && i < _turns.Count ? _turns[i] : null;

    private int? IndexOf(ChatTurnViewModel? turn)
    {
        if (turn is null) return null;
        var key = turn.Record.Execution?.ApplicationRunId ?? turn.Record.TurnId;
        for (var i = 0; i < _turns.Count; i++)
        {
            var item = _turns[i];
            if (ReferenceEquals(item, turn) || string.Equals(item.Record.Execution?.ApplicationRunId ?? item.Record.TurnId,
                    key, StringComparison.Ordinal)) return i;
        }
        return null;
    }

    internal void SetViewport(int current, int firstVisible, int lastVisible)
    {
        if (_current == current && _firstVisible == firstVisible && _lastVisible == lastVisible) return;
        (_current, _firstVisible, _lastVisible) = (current, firstVisible, lastVisible);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_turns.Count < 2 || MarkBrush is not { } ink) return;

        var count = MarkCount;
        var hovered = ActiveIndex is { } index ? MarkIndex(index, count) : -1;
        var first = _firstVisible >= 0 ? MarkIndex(_firstVisible, count) : -1;
        var last = _lastVisible >= 0 ? MarkIndex(_lastVisible, count) : -1;
        // Draw one strip per available slot. Pointer and keyboard still select individual turns.
        for (var mark = 0; mark < count; mark++)
        {
            var distance = hovered < 0 ? int.MaxValue : Math.Abs(mark - hovered);
            var width = distance switch { 0 => StepButtonWidth, 1 => 16, 2 => 10, _ => 8 };
            var x = (StepButtonWidth - width) / 2;
            using var opacity = context.PushOpacity(distance == 0 ? 1 : mark >= first && mark <= last ? 0.85 : 0.38);
            context.DrawRectangle(ink, null, new Rect(x, RailHeight * mark / (count - 1), width, 2), 1, 1);
        }
    }

    private int MarkIndex(int index, int count) => Round(index * (count - 1d) / (_turns.Count - 1));

    private int IndexFromPointer(Point point) => RailHeight <= 0 ? 0 :
        Round(Math.Clamp((point.Y - 1) / RailHeight, 0, 1) * (_turns.Count - 1));

    private static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _pointerIndex = IndexFromPointer(e.GetPosition(this));
        UpdatePreview();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Pointer.Type == PointerType.Mouse) _keyboardOwnsTooltip = false;
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _pressedPointer = e.Pointer;
            _pressedTurn = TurnAt(IndexFromPointer(e.GetPosition(this)));
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointerIndex = null;
        _pressedPointer = null;
        _pressedTurn = null;
        UpdatePreview();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressedPointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
        var target = IndexOf(_pressedTurn);
        _pressedPointer = null;
        _pressedTurn = null;
        if (target is not { } index || _turns.Count < 2) return;
        TurnSelected?.Invoke(index);
        e.Handled = true;
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _keyboardIndex = Math.Max(0, _current);
        UpdatePreview();
        _keyboardOwnsTooltip = e.NavigationMethod == NavigationMethod.Tab;
        if (_keyboardOwnsTooltip) ToolTip.SetIsOpen(this, true);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _keyboardOwnsTooltip = false;
        _keyboardIndex = null;
        UpdatePreview();
        if (!IsPointerOver) ToolTip.SetIsOpen(this, false);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_turns.Count < 2 || e.KeyModifiers != KeyModifiers.None) return;
        var index = _keyboardIndex ?? Math.Max(0, _current);
        if (e.Key is Key.Enter or Key.Space)
        {
            TurnSelected?.Invoke(index);
            e.Handled = true;
            return;
        }
        var next = e.Key switch
        {
            Key.Up => Math.Max(0, index - 1),
            Key.Down => Math.Min(_turns.Count - 1, index + 1),
            Key.Home => 0,
            Key.End => _turns.Count - 1,
            _ => -1
        };
        if (next < 0) return;
        _pointerIndex = null;
        _keyboardIndex = next;
        UpdatePreview();
        e.Handled = true;
    }

    private void UpdatePreview()
    {
        var turn = ActiveIndex is { } index && index >= 0 && index < _turns.Count ? _turns[index] : null;
        if (SetAndRaise(PreviewTurnProperty, ref _previewTurn, turn)) InvalidateVisual();
    }
}
