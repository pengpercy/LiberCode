using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

public sealed class FindTextBlock : SelectableTextBlock
{
    public static readonly StyledProperty<string?> FindQueryProperty =
        AvaloniaProperty.Register<FindTextBlock, string?>(nameof(FindQuery));

    private int[]? _offsets;
    private List<(int Offset, string Label)>? _inlineLabels;
    private int? _dragStart;

    static FindTextBlock() => AffectsRender<FindTextBlock>(FindQueryProperty);

    public FindTextBlock() => ContextRequested += ShowCopyMenu;

    internal MarkdownBody? SelectionOwner { get; init; }
    internal string SelectionSeparator { get; set; } = "\n\n";
    internal int TextLength => Text?.Length ?? Inlines?.Text?.Length ?? 0;

    public string? FindQuery
    {
        get => GetValue(FindQueryProperty);
        set => SetValue(FindQueryProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == FindQueryProperty || change.Property == TextProperty)
            _offsets = null;
        base.OnPropertyChanged(change);
    }

    internal int[] FindOffsets()
    {
        if (_offsets is not null) return _offsets;
        var query = FindQuery?.Trim();
        if (string.IsNullOrEmpty(query)) return [];
        // An inline file/link control takes one replacement-character slot in the text layout.
        var text = Text ?? string.Concat(Inlines?.Select(inline => inline is Run run ? run.Text : "\uFFFC") ?? []);
        return _offsets = ThreadFind.Occurrences(text, query).ToArray();
    }

    internal Rect BoundsForOffset(int offset) => TextLayout.HitTestTextPosition(offset);

    internal int OffsetAt(Point position)
    {
        var hit = TextLayout.HitTestPoint(position - new Point(Padding.Left, Padding.Top));
        return Math.Clamp(hit.TextPosition, 0, TextLength);
    }

    internal void AddInlineLabel(int offset, string label) => (_inlineLabels ??= []).Add((offset, label));

    internal string CopyText()
    {
        var selected = SelectedText;
        if (_inlineLabels is null || selected.Length == 0) return selected;

        // TextLayout reserves one character for each embedded file chip or link.
        var start = Math.Min(SelectionStart, SelectionEnd);
        var copied = new System.Text.StringBuilder();
        var consumed = 0;
        foreach (var (offset, label) in _inlineLabels)
        {
            var index = offset - start;
            if (index < 0) continue;
            if (index >= selected.Length) break;
            copied.Append(selected, consumed, index - consumed).Append(label);
            consumed = index + 1;
        }
        return copied.Append(selected, consumed, selected.Length - consumed).ToString();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var isLeft = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;
        if (isLeft) SelectionOwner?.ClearBlockSelection();
        base.OnPointerPressed(e);
        _dragStart = isLeft && e.ClickCount == 1 && e.Pointer.Type == PointerType.Mouse ? SelectionStart : null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_dragStart is { } start && e.Pointer.Captured == this && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            SelectionOwner?.ExtendSelection(this, start, e.GetPosition(SelectionOwner)) == true)
        {
            e.Handled = true;
            return;
        }
        base.OnPointerMoved(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        _dragStart = null;
        // Keep the cross-block range when opening the context menu in a different paragraph.
        if (e.InitialPressMouseButton == MouseButton.Right && SelectionOwner?.HasBlockSelection == true && e.Pointer.Captured == this)
            e.Pointer.Capture(null);
        base.OnPointerReleased(e);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        var (start, end) = (SelectionStart, SelectionEnd);
        base.OnLostFocus(e);
        if (SelectionOwner is { HasBlockSelection: true } owner)
        {
            SetCurrentValue(SelectionStartProperty, start);
            SetCurrentValue(SelectionEndProperty, end);
            Dispatcher.UIThread.Post(owner.ClearUnfocusedSelection);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var shortcuts = Application.Current?.PlatformSettings?.HotkeyConfiguration;
        if (shortcuts?.Copy.Any(gesture => gesture.Matches(e)) == true)
        {
            CopySelection();
            e.Handled = true;
        }
        else if (SelectionOwner is { } owner && shortcuts?.SelectAll.Any(gesture => gesture.Matches(e)) == true)
        {
            owner.SelectAllBlocks();
            e.Handled = true;
        }
        else
            base.OnKeyDown(e);
    }

    private void ShowCopyMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source != this) return;
        e.Handled = true;
        if (!CanCopy && SelectionOwner?.HasBlockSelection != true) return;
        if (ContextMenu is null)
        {
            var copy = new MenuItem { InputGesture = TextBox.CopyGesture };
            copy[!MenuItem.HeaderProperty] = new DynamicResourceExtension("ui:复制");
            copy.Click += (_, _) => CopySelection();
            ContextMenu = new ContextMenu { Items = { copy } };
        }
        ContextMenu.Placement = e.TryGetPosition(this, out _) ? PlacementMode.Pointer : PlacementMode.Bottom;
        ContextMenu.Open(this);
    }

    private async void CopySelection()
    {
        if (SelectionOwner?.HasBlockSelection != true && _inlineLabels is null)
        {
            Copy();
            return;
        }

        var text = SelectionOwner?.CopyBlockSelection() ?? CopyText();
        if (text.Length == 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(text); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Runtime.InteropServices.ExternalException)
        {
            System.Diagnostics.Trace.TraceWarning("Unable to copy chat selection: {0}", ex.Message);
        }
    }

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        var query = FindQuery?.Trim();
        if (query is { Length: > 0 } &&
            this.TryFindResource("WarningSurfaceBrush", out var resource) && resource is IBrush brush)
        {
            foreach (var offset in FindOffsets())
                foreach (var rect in TextLayout.HitTestTextRange(offset, query.Length))
                    context.FillRectangle(brush, new Rect(rect.X + origin.X, rect.Y + origin.Y, rect.Width, rect.Height));
        }
        base.RenderTextLayout(context, origin);
    }
}
