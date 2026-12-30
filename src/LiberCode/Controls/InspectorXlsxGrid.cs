using System.Buffers;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

/// <summary>One bounded, passive worksheet viewport. The workspace supplies only its currently owned cached sheet.</summary>
public sealed class InspectorXlsxGrid : UserControl
{
    public static readonly StyledProperty<XlsxSheetPreview?> SheetProperty =
        AvaloniaProperty.Register<InspectorXlsxGrid, XlsxSheetPreview?>(nameof(Sheet));
    public static readonly StyledProperty<bool> FirstRowAsHeaderProperty =
        AvaloniaProperty.Register<InspectorXlsxGrid, bool>(nameof(FirstRowAsHeader));
    public static readonly StyledProperty<bool> AllowCachedRangeCopyProperty =
        AvaloniaProperty.Register<InspectorXlsxGrid, bool>(nameof(AllowCachedRangeCopy));
    public bool AllowCachedRangeCopy { get => GetValue(AllowCachedRangeCopyProperty); set => SetValue(AllowCachedRangeCopyProperty, value); }
    public static readonly StyledProperty<bool> AllowCachedWholeSheetCopyProperty =
        AvaloniaProperty.Register<InspectorXlsxGrid, bool>(nameof(AllowCachedWholeSheetCopy));
    public bool AllowCachedWholeSheetCopy { get => GetValue(AllowCachedWholeSheetCopyProperty); set => SetValue(AllowCachedWholeSheetCopyProperty, value); }
    public static readonly DirectProperty<InspectorXlsxGrid, bool> CanCopyWholeSheetProperty =
        AvaloniaProperty.RegisterDirect<InspectorXlsxGrid, bool>(nameof(CanCopyWholeSheet), grid => grid.CanCopyWholeSheet);
    private bool _canCopyWholeSheet;
    private CachedRangeCopy? _wholeSheetCopy;
    private object? _wholeSheetReceiptOwner;
    public static readonly StyledProperty<object?> WholeSheetOwnerProperty =
        AvaloniaProperty.Register<InspectorXlsxGrid, object?>(nameof(WholeSheetOwner));
    public object? WholeSheetOwner { get => GetValue(WholeSheetOwnerProperty); set => SetValue(WholeSheetOwnerProperty, value); }
    private long _wholeSheetEpoch;
    public bool CanCopyWholeSheet => _canCopyWholeSheet;
    internal CachedRangeCopy? CaptureWholeSheetCopy() => AllowCachedWholeSheetCopy && IsEffectivelyVisible && IsEffectivelyEnabled &&
        WholeSheetOwner is not null && ReferenceEquals(WholeSheetOwner, _wholeSheetReceiptOwner) ? _wholeSheetCopy : null;
    internal bool OwnsWholeSheetCopy(CachedRangeCopy copy) => ReferenceEquals(CaptureWholeSheetCopy(), copy) &&
        ReferenceEquals(Sheet, copy.Sheet) && _selected == copy.Selection;
    public bool FirstRowAsHeader { get => GetValue(FirstRowAsHeaderProperty); set => SetValue(FirstRowAsHeaderProperty, value); }
    public static readonly DirectProperty<InspectorXlsxGrid, string> SelectedAddressProperty =
        AvaloniaProperty.RegisterDirect<InspectorXlsxGrid, string>(nameof(SelectedAddress), grid => grid.SelectedAddress);
    public static readonly DirectProperty<InspectorXlsxGrid, string> SelectedValueProperty =
        AvaloniaProperty.RegisterDirect<InspectorXlsxGrid, string>(nameof(SelectedValue), grid => grid.SelectedValue);

    public static readonly DirectProperty<InspectorXlsxGrid, bool> CanCopyCellProperty =
        AvaloniaProperty.RegisterDirect<InspectorXlsxGrid, bool>(nameof(CanCopyCell), grid => grid.CanCopyCell);

    public static readonly DirectProperty<InspectorXlsxGrid, bool> CanCopyRangeProperty =
        AvaloniaProperty.RegisterDirect<InspectorXlsxGrid, bool>(nameof(CanCopyRange), grid => grid.CanCopyRange);
    private bool _canCopyRange;
    public bool CanCopyRange => _canCopyRange;
    internal sealed record CachedRangeCopy(XlsxSheetPreview Sheet, XlsxGridSelection Selection, string Text);
    private CachedRangeCopy? _rangeCopy;
    internal CachedRangeCopy? CaptureRangeCopy() => AllowCachedRangeCopy && IsEffectivelyVisible && IsEffectivelyEnabled ? _rangeCopy : null;
    internal bool OwnsRangeCopy(CachedRangeCopy copy) => ReferenceEquals(CaptureRangeCopy(), copy) &&
        ReferenceEquals(Sheet, copy.Sheet) && _selected == copy.Selection;

    public XlsxSheetPreview? Sheet { get => GetValue(SheetProperty); set => SetValue(SheetProperty, value); }
    private string _selectedAddress = "";
    private string _selectedValue = "";
    public string SelectedAddress => _selectedAddress;
    public string SelectedValue => _selectedValue;
    private bool _canCopyCell;
    public bool CanCopyCell => _canCopyCell;
    // Retired before every selection change or sheet/whole-sheet owner
    // replacement, even if a subsequent cell has exactly the same value.
    internal long CellSelectionVisit => _wholeSheetEpoch;

    // Direct properties are raised separately and their observers can reenter
    // keyboard or pointer copy before PublishSelection finishes. The actual
    // current cached cell, not a mixed address/value notification snapshot,
    // is the authority both when capturing and before clipboard handoff.
    internal bool OwnsCellCopy(XlsxSheetPreview sheet, long visit, string address, string value) =>
        CellSelectionVisit == visit && ReferenceEquals(Sheet, sheet) &&
        IsEffectivelyVisible && IsEffectivelyEnabled && _canCopyCell &&
        _selected is { IsRange: false } selection && address.Length != 0 &&
        string.Equals(selection.Address, address, StringComparison.Ordinal) &&
        HasCopyableCachedCell(sheet, selection.Focus) &&
        string.Equals(sheet.ValueAt(selection.Focus), value, StringComparison.Ordinal) &&
        string.Equals(_selectedAddress, address, StringComparison.Ordinal) &&
        string.Equals(_selectedValue, value, StringComparison.Ordinal);

    public bool OwnsSelection(XlsxSheetPreview? sheet) => sheet is not null && ReferenceEquals(Sheet, sheet) &&
        _selected is { IsRange: false } && IsEffectivelyVisible;

    private const int VisibleRows = 20;
    private const int VisibleColumns = 12;
    private const double CellWidth = 90;
    private readonly StackPanel _body = new() { Spacing = 2 };
    private readonly Dictionary<XlsxGridCell, Button> _cells = [];
    private XlsxGridSelection? _selected;
    private int[] _rows = [];
    private int[] _cols = [];
    private int _firstRow;
    private int _firstColumn;

    public InspectorXlsxGrid()
    {
        Focusable = true;
        IsTabStop = true;
        var scroll = new ScrollViewer
        {
            Content = _body,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            MaxHeight = 510
        };
        Content = scroll;
        AddHandler(KeyDownEvent, OnGridKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        AttachedToVisualTree += (_, _) => PublishRangeCopy();
        DetachedFromVisualTree += (_, _) => RetireRangeCopy();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AllowCachedRangeCopyProperty)
        {
            PublishRangeCopy();
            return;
        }
        if (change.Property == AllowCachedWholeSheetCopyProperty || change.Property == WholeSheetOwnerProperty)
        {
            RetireWholeSheetCopy();
            return;
        }
        if (change.Property != SheetProperty && change.Property != FirstRowAsHeaderProperty) return;
        RetireRangeCopy();
        var navigation = Sheet?.Navigation;
        _rows = navigation is null ? [] : Enumerable.Range(1, navigation.RowCount).Where(row => (!FirstRowAsHeader || row > 1) && navigation.IsVisibleRow(row)).ToArray();
        _cols = navigation is null ? [] : Enumerable.Range(1, navigation.ColumnCount).Where(navigation.IsVisibleColumn).ToArray();
        _firstRow = _firstColumn = 0;
        _selected = navigation?.Select(new(FirstRowAsHeader ? 2 : 1, 1)) is { } first ? new(first, first) : null;
        BuildCells();
        PublishSelection();
    }

    private void Select(XlsxGridCell? cell, bool takeFocus)
    {
        if (cell is null || (FirstRowAsHeader && cell.Value.Row < 2) || Sheet?.Navigation is not { } navigation ||
            navigation.Select(cell.Value) != cell || !IsEffectivelyVisible) return;
        SelectRange(new(cell.Value, cell.Value), takeFocus);
    }

    private void SelectRange(XlsxGridSelection range, bool takeFocus, CachedRangeCopy? wholeSheet = null)
    {
        var epoch = _wholeSheetEpoch + 1;
        var wholeOwner = WholeSheetOwner;
        var wholeWorkspace = wholeSheet is null ? null : DataContext as MainWindowViewModel;
        var wholeWindow = wholeSheet is null ? null : TopLevel.GetTopLevel(this) as Window;
        var wholeFocus = wholeWindow?.FocusManager?.GetFocusedElement();
        bool CurrentWhole() => wholeSheet is null ||
            epoch == _wholeSheetEpoch && AllowCachedWholeSheetCopy &&
            wholeOwner is not null && ReferenceEquals(WholeSheetOwner, wholeOwner) &&
            wholeWorkspace is not null && ReferenceEquals(DataContext, wholeWorkspace) &&
            ReferenceEquals(wholeWorkspace.CaptureInspectorOdsWholeSheetOwner(wholeSheet.Sheet), wholeOwner) &&
            !FirstRowAsHeader && ReferenceEquals(Sheet, wholeSheet.Sheet) &&
            this.IsAttachedToVisualTree() && IsEffectivelyVisible && IsEffectivelyEnabled &&
            wholeWindow is { IsActive: true, IsVisible: true } &&
            ReferenceEquals(TopLevel.GetTopLevel(this), wholeWindow);
        bool CurrentWholeSelection() => CurrentWhole() &&
            (wholeSheet is null || _selected == wholeSheet.Selection);
        bool WholeFocusUnchanged() => wholeSheet is null ||
            wholeFocus is not null && ReferenceEquals(wholeWindow?.FocusManager?.GetFocusedElement(), wholeFocus);
        RetireRangeCopy();
        // Retiring a previous whole receipt can synchronously select a
        // different cached sheet. Never overwrite its fresh selection.
        if (!CurrentWhole() || !WholeFocusUnchanged()) return;
        _selected = range;
        var rowIndex = Array.IndexOf(_rows, range.Focus.Row);
        var colIndex = Array.IndexOf(_cols, range.Focus.Column);
        if (rowIndex < 0 || colIndex < 0) { _selected = null; PublishSelection(); return; }
        var previousRow = _firstRow;
        var previousColumn = _firstColumn;
        _firstRow = RetainVisibleIndex(_firstRow, rowIndex, VisibleRows);
        _firstColumn = RetainVisibleIndex(_firstColumn, colIndex, VisibleColumns);
        if (previousRow != _firstRow || previousColumn != _firstColumn) BuildCells();
        else RefreshSelection();
        if (!CurrentWholeSelection()) return;
        if (wholeSheet is null) PublishSelection();
        else
        {
            // Each direct-property notification can reenter sheet selection,
            // so stop publishing immediately when the exact owner retires.
            SetAndRaise(SelectedAddressProperty, ref _selectedAddress, range.Address);
            if (!CurrentWholeSelection()) return;
            SetAndRaise(SelectedValueProperty, ref _selectedValue, "");
            if (!CurrentWholeSelection()) return;
            SetAndRaise(CanCopyCellProperty, ref _canCopyCell, false);
            if (!CurrentWholeSelection()) return;
            PublishRangeCopy();
        }
        if (!CurrentWholeSelection()) return;
        if (takeFocus)
        {
            if (!WholeFocusUnchanged()) return;
            if (_cells.TryGetValue(range.Focus, out var selectedButton)) selectedButton.BringIntoView();
            if (!CurrentWholeSelection() || !WholeFocusUnchanged()) return;
            Focus();
        }
        // Only a deliberate, fully admitted primary+A creates a whole-sheet
        // receipt. Equal manual rectangles, reentrant selection or retirement
        // cannot confer the same clipboard authority.
        if (wholeSheet is not null && CurrentWholeSelection() && IsFocused &&
            ReferenceEquals(wholeWindow?.FocusManager?.GetFocusedElement(), this))
        {
            _wholeSheetCopy = wholeSheet;
            _wholeSheetReceiptOwner = wholeOwner;
            SetAndRaise(CanCopyWholeSheetProperty, ref _canCopyWholeSheet, true);
        }
    }

    private void PublishSelection()
    {
        SetAndRaise(SelectedAddressProperty, ref _selectedAddress, _selected?.Address ?? "");
        SetAndRaise(SelectedValueProperty, ref _selectedValue,
            _selected is { IsRange: false } cell ? Sheet?.ValueAt(cell.Focus) ?? "" : "");
        SetAndRaise(CanCopyCellProperty, ref _canCopyCell, _selected is { IsRange: false } selected &&
            Sheet is { } sheet && HasCopyableCachedCell(sheet, selected.Focus));
        PublishRangeCopy();
    }

    // Header-mode cached tables can contain a visual blank where the
    // original delimited record omitted its trailing field. It has no copy
    // authority; an explicitly present empty source cell still does.
    private bool HasCopyableCachedCell(XlsxSheetPreview sheet, XlsxGridCell cell) =>
        !FirstRowAsHeader || cell.Row > 1 && cell.Row <= sheet.Rows.Count &&
        cell.Column > 0 && cell.Column <= sheet.Rows[cell.Row - 1].Count;

    // This is a snapshot of the actual current cached selection, not a new file
    // read. Its identity is retired even when a later selection has equal values.
    private void RetireRangeCopy()
    {
        ++_wholeSheetEpoch;
        _wholeSheetCopy = null;
        _wholeSheetReceiptOwner = null;
        _rangeCopy = null;
        SetAndRaise(CanCopyRangeProperty, ref _canCopyRange, false);
        SetAndRaise(CanCopyWholeSheetProperty, ref _canCopyWholeSheet, false);
    }

    private void RetireWholeSheetCopy()
    {
        ++_wholeSheetEpoch;
        _wholeSheetCopy = null;
        _wholeSheetReceiptOwner = null;
        SetAndRaise(CanCopyWholeSheetProperty, ref _canCopyWholeSheet, false);
    }

    private void PublishRangeCopy()
    {
        _rangeCopy = AllowCachedRangeCopy && !FirstRowAsHeader &&
            Sheet is { Truncated: false, Navigation: { } navigation } sheet &&
            _selected is { IsRange: true } selection &&
            TryFormatRange(sheet, navigation, selection) is { } text
                ? new(sheet, selection, text) : null;
        SetAndRaise(CanCopyRangeProperty, ref _canCopyRange, _rangeCopy is not null);
    }

    private static string? TryFormatRange(XlsxSheetPreview sheet, XlsxSheetNavigation navigation,
        XlsxGridSelection selection)
    {
        const int maxBytes = 64 * 1024;
        const int maxCells = 1000;
        var raw = new XlsxGridRectangle(Math.Min(selection.Anchor.Row, selection.Focus.Row),
            Math.Min(selection.Anchor.Column, selection.Focus.Column),
            Math.Max(selection.Anchor.Row, selection.Focus.Row),
            Math.Max(selection.Anchor.Column, selection.Focus.Column));
        if ((long)(raw.Bottom - raw.Top + 1) * (raw.Right - raw.Left + 1) > maxCells ||
            navigation.Cover(selection) != raw) return null;

        var text = new StringBuilder();
        var bytes = 0;
        for (var row = raw.Top; row <= raw.Bottom; row++)
        {
            if (!navigation.IsVisibleRow(row)) return null;
            if (row != raw.Top && !Separator('\n')) return null;
            for (var col = raw.Left; col <= raw.Right; col++)
            {
                var cell = new XlsxGridCell(row, col);
                if (!navigation.IsVisibleColumn(col) || navigation.Anchor(cell) != cell) return null;
                if (col != raw.Left && !Separator('\t')) return null;
                var value = sheet.ValueAt(cell);
                var remaining = value.AsSpan();
                while (!remaining.IsEmpty)
                {
                    if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done ||
                        rune == Rune.ReplacementChar ||
                        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                            UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ||
                        (bytes += rune.Utf8SequenceLength) > maxBytes) return null;
                    remaining = remaining[consumed..];
                }
                text.Append(value);
            }
        }
        return text.ToString();

        bool Separator(char separator)
        {
            if (++bytes > maxBytes) return false;
            text.Append(separator);
            return true;
        }
    }

    private static int RetainVisibleIndex(int first, int selected, int count) =>
        selected < first ? selected : selected >= first + count ? selected - count + 1 : first;

    private void BuildCells()
    {
        _cells.Clear();
        _body.Children.Clear();
        if (Sheet is not { Navigation: { } navigation } sheet || _selected is null) return;
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        header.Children.Add(Label("", 42));
        foreach (var column in _cols.Skip(_firstColumn).Take(VisibleColumns))
        {
            var coordinate = new XlsxGridCell(1, column).Address.TrimEnd('1');
            var value = FirstRowAsHeader ? sheet.ValueAt(new(1, column)) : coordinate;
            var label = Label(value, CellWidth, FirstRowAsHeader);
            if (FirstRowAsHeader)
            {
                AutomationProperties.SetName(label, string.IsNullOrEmpty(value) ? coordinate : value);
                ToolTip.SetTip(label, value);
            }
            header.Children.Add(label);
        }
        _body.Children.Add(header);
        foreach (var row in _rows.Skip(_firstRow).Take(VisibleRows))
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            line.Children.Add(Label(row.ToString(System.Globalization.CultureInfo.InvariantCulture), 42));
            foreach (var col in _cols.Skip(_firstColumn).Take(VisibleColumns))
            {
                var target = new XlsxGridCell(row, col);
                var anchor = navigation.Anchor(target);
                var text = anchor == target ? sheet.ValueAt(anchor) : "";
                var cell = new Button
                {
                    Width = CellWidth, Height = 27, MinWidth = 0, IsTabStop = false, Padding = new Thickness(4, 1),
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis },
                    Classes = { "ghost", "xlsxGridCell" }
                };
                AutomationProperties.SetName(cell, target.Address);
                ToolTip.SetTip(cell, anchor == target ? text : anchor.Address);
                // Shift on the actual current XLSX cell extends from the
                // existing anchor, using the same bounded cached selection
                // and clipboard validation as keyboard range selection.
                // Consume the native press before Button's normal click;
                // no deferred pointer state survives a visit or rebuild.
                cell.AddHandler(PointerPressedEvent, (_, args) =>
                {
                    if (args.Handled || args.Pointer.Type != PointerType.Mouse || args.ClickCount != 1 ||
                        args.KeyModifiers != KeyModifiers.Shift ||
                        args.GetCurrentPoint(cell).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
                        !AllowCachedRangeCopy || FirstRowAsHeader || !IsEffectivelyVisible || !IsEffectivelyEnabled ||
                        !cell.IsAttachedToVisualTree() || !cell.IsEffectivelyVisible || !cell.IsEffectivelyEnabled ||
                        !ReferenceEquals(TopLevel.GetTopLevel(cell), TopLevel.GetTopLevel(this)) ||
                        !ReferenceEquals(Sheet, sheet) || _cells.GetValueOrDefault(target) != cell ||
                        args.Source is not Visual source ||
                        !(ReferenceEquals(cell, source) || cell.IsVisualAncestorOf(source)) ||
                        _selected is not { } current) return;
                    var range = new XlsxGridSelection(current.Anchor, target);
                    if (navigation.Cover(range) is null) return;
                    args.Handled = true;
                    SelectRange(range, takeFocus: true);
                }, RoutingStrategies.Tunnel);
                cell.Click += (_, _) =>
                {
                    if (ReferenceEquals(Sheet, sheet) && _cells.GetValueOrDefault(target) == cell &&
                        cell.IsEffectivelyVisible) Select(navigation.Select(target), takeFocus: true);
                };
                _cells[target] = cell;
                line.Children.Add(cell);
            }
            _body.Children.Add(line);
        }
        RefreshSelection();

        static TextBlock Label(string text, double width, bool trim = false) => new()
        {
            Text = text, Width = width, Height = 26, VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center, TextTrimming = trim ? TextTrimming.CharacterEllipsis : TextTrimming.None, Classes = { "muted" }
        };
    }

    private void RefreshSelection()
    {
        if (Sheet?.Navigation is not { } navigation) return;
        var covered = _selected is { } selection ? navigation.Cover(selection) : null;
        foreach (var (address, cell) in _cells)
            cell.Classes.Set("selected", covered is { } region && navigation.Contains(region, address));
    }

    // A single cached-edge contraction, not general primary-arrow navigation.
    // The focus and viewport already belong to this exact mounted row.
    private void TryCollapseCachedMergedRightEdge(KeyEventArgs args, Visual source,
        XlsxSheetNavigation navigation, XlsxGridSelection current)
    {
        if (!OperatingSystem.IsLinux() || args.Key != Key.Right || args.PhysicalKey != PhysicalKey.ArrowRight ||
            !ReferenceEquals(source, this) || !IsFocused || FirstRowAsHeader || !AllowCachedRangeCopy ||
            AllowCachedWholeSheetCopy || _wholeSheetCopy is not null || _rangeCopy is not null ||
            _canCopyWholeSheet || _canCopyRange || _canCopyCell ||
            _selectedAddress != current.Address || _selectedValue.Length != 0 ||
            Sheet is not { Truncated: false, OdsCellTypes: null } sheet ||
            DataContext is not MainWindowViewModel workspace ||
            workspace.ActiveInspectorFile is not { } file || workspace.ActiveThread is not { } thread ||
            workspace.CaptureInspectorXlsxRangeOwner(sheet) is not { } owner ||
            TopLevel.GetTopLevel(this) is not Window { IsActive: true, IsVisible: true } window ||
            !current.IsRange || current.Anchor.Row != current.Focus.Row ||
            current.Anchor.Column + 1 != current.Focus.Column ||
            navigation.Anchor(current.Anchor) != current.Anchor ||
            navigation.Anchor(current.Focus) != current.Focus ||
            navigation.Cover(new(current.Anchor, current.Anchor)) !=
                new XlsxGridRectangle(current.Anchor.Row, current.Anchor.Column, current.Anchor.Row, current.Anchor.Column) ||
            current.Focus.Column >= navigation.ColumnCount ||
            navigation.Cover(new(current.Focus, current.Focus)) !=
                new XlsxGridRectangle(current.Focus.Row, current.Focus.Column, current.Focus.Row, navigation.ColumnCount) ||
            navigation.Cover(current) !=
                new XlsxGridRectangle(current.Anchor.Row, current.Anchor.Column, current.Anchor.Row, navigation.ColumnCount) ||
            navigation.CollapseMove(current, 0, 1) != current.Focus ||
            !navigation.IsVisibleRow(current.Anchor.Row)) return;

        var mounted = new List<(XlsxGridCell Address, Button Cell)>();
        for (var column = current.Anchor.Column; column <= navigation.ColumnCount; column++)
        {
            var address = new XlsxGridCell(current.Anchor.Row, column);
            if (!navigation.IsVisibleColumn(column) ||
                column > current.Anchor.Column && navigation.Anchor(address) != current.Focus ||
                !_cells.TryGetValue(address, out var cell) || !cell.Classes.Contains("selected") ||
                !cell.IsAttachedToVisualTree() || !cell.IsEffectivelyVisible || !cell.IsEffectivelyEnabled) return;
            mounted.Add((address, cell));
        }
        if (_cells.Values.Count(cell => cell.Classes.Contains("selected")) != mounted.Count) return;
        var visit = workspace.ComposerDraftVisit;
        var checkout = workspace.InspectorViewportCheckout;
        var epoch = _wholeSheetEpoch;
        var collapsed = new XlsxGridSelection(current.Focus, current.Focus);
        bool Owns(long expectedEpoch, XlsxGridSelection selection) =>
            _wholeSheetEpoch == expectedEpoch && _selected == selection &&
            ReferenceEquals(DataContext, workspace) && ReferenceEquals(Sheet, sheet) &&
            ReferenceEquals(workspace.ActiveThread, thread) &&
            workspace.Threads.Count(item => item.ThreadId == thread.ThreadId) == 1 &&
            workspace.Threads.Any(item => ReferenceEquals(item, thread)) &&
            ReferenceEquals(workspace.ActiveInspectorFile, file) && workspace.ComposerDraftVisit == visit &&
            string.Equals(workspace.InspectorViewportCheckout, checkout, StringComparison.Ordinal) &&
            !workspace.IsViewingNativeAgent && ReferenceEquals(workspace.CaptureInspectorXlsxRangeOwner(sheet), owner) &&
            !FirstRowAsHeader && AllowCachedRangeCopy && !AllowCachedWholeSheetCopy &&
            this.IsAttachedToVisualTree() && IsEffectivelyVisible && IsEffectivelyEnabled &&
            window.IsVisible && ReferenceEquals(TopLevel.GetTopLevel(this), window) &&
            mounted.All(item => _cells.GetValueOrDefault(item.Address) == item.Cell &&
                item.Cell.IsAttachedToVisualTree() && item.Cell.IsEffectivelyVisible && item.Cell.IsEffectivelyEnabled &&
                ReferenceEquals(TopLevel.GetTopLevel(item.Cell), window));
        bool InputOwned() => window.IsActive && !workspace.IsOverlayOpen && !workspace.IsSettingsOpen &&
            !workspace.IsModelPickerOpen && IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), this);

        if (!Owns(epoch, current) || !InputOwned()) return;
        args.Handled = true;
        RetireRangeCopy();
        if (!Owns(epoch + 1, current) || !InputOwned()) return;

        // No remount or scroll is necessary: the merged focus coverage is
        // identical, with just the adjacent ordinary anchor removed.
        _selected = collapsed;
        mounted[0].Cell.Classes.Set("selected", false);
        if (!Owns(epoch + 1, collapsed)) return;
        SetAndRaise(SelectedAddressProperty, ref _selectedAddress, collapsed.Address);
        if (!Owns(epoch + 1, collapsed)) return;
        SetAndRaise(SelectedValueProperty, ref _selectedValue, sheet.ValueAt(collapsed.Focus));
        if (!Owns(epoch + 1, collapsed)) return;
        // Only passive publication follows the commit. A focus-only drift
        // does not leave mixed display values; a new owner/epoch stops it.
        SetAndRaise(CanCopyCellProperty, ref _canCopyCell, HasCopyableCachedCell(sheet, collapsed.Focus));
        // The prior range copy was retired; this is not a new range or whole
        // sheet receipt, and no actual copy, focus or viewport action follows.
    }

    private void OnGridKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || !IsEffectivelyVisible || Sheet?.Navigation is not { } navigation ||
            _selected is not { } current || args.Source is not Visual source ||
            !(ReferenceEquals(this, source) || this.IsVisualAncestorOf(source))) return;
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.Key == Key.A && args.KeyModifiers == primary && AllowCachedWholeSheetCopy && WholeSheetOwner is not null && !FirstRowAsHeader &&
            IsEffectivelyEnabled && source is InputElement { IsFocused: true } focused &&
            (ReferenceEquals(focused, this) || focused is Button cell && cell.Classes.Contains("xlsxGridCell")) &&
            TopLevel.GetTopLevel(this) is Window { IsActive: true, IsVisible: true } window &&
            ReferenceEquals(window.FocusManager?.GetFocusedElement(), focused) && Sheet is { Truncated: false } sheet)
        {
            // This ODS-only formatter uses immutable declared cell types;
            // never reuse the raw XLSX range serializer for signed strings.
            var whole = new XlsxGridSelection(new(1, 1), new(navigation.RowCount, navigation.ColumnCount));
            if (whole.IsRange && OdsWholeSheetClipboard.TryFormat(sheet) is { } text)
            {
                args.Handled = true;
                SelectRange(whole, takeFocus: true, wholeSheet: new(sheet, whole, text));
            }
            return;
        }
        if (args.KeyModifiers == KeyModifiers.Control)
        {
            TryCollapseCachedMergedRightEdge(args, source, navigation, current);
            return;
        }
        if (args.KeyModifiers != KeyModifiers.None && args.KeyModifiers != KeyModifiers.Shift &&
            args.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Shift)) return;
        var delta = args.Key switch
        {
            Key.Up => (-1, 0), Key.Down => (1, 0),
            Key.Left => (0, -1), Key.Right => (0, 1),
            _ => (0, 0)
        };
        if (delta == (0, 0) || FirstRowAsHeader && args.KeyModifiers != KeyModifiers.None) return;
        if (args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            args.Handled = true;
            SelectRange(navigation.ExtendToCachedEdge(current, delta.Item1, delta.Item2), takeFocus: true);
            return;
        }
        if (args.KeyModifiers == KeyModifiers.Shift)
        {
            args.Handled = true;
            SelectRange(navigation.Extend(current, delta.Item1, delta.Item2), takeFocus: true);
            return;
        }
        args.Handled = true;
        Select(navigation.CollapseMove(current, delta.Item1, delta.Item2), takeFocus: true);
    }
}
