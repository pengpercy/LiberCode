using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Preview;

namespace LiberCode.Controls;

/// <summary>One bounded, passive worksheet viewport. The workspace supplies only its currently owned cached sheet.</summary>
public sealed class InspectorXlsxGrid : UserControl
{
    public static readonly StyledProperty<XlsxSheetPreview?> SheetProperty =
        AvaloniaProperty.Register<InspectorXlsxGrid, XlsxSheetPreview?>(nameof(Sheet));
    public static readonly DirectProperty<InspectorXlsxGrid, string> SelectedAddressProperty =
        AvaloniaProperty.RegisterDirect<InspectorXlsxGrid, string>(nameof(SelectedAddress), grid => grid.SelectedAddress);
    public static readonly DirectProperty<InspectorXlsxGrid, string> SelectedValueProperty =
        AvaloniaProperty.RegisterDirect<InspectorXlsxGrid, string>(nameof(SelectedValue), grid => grid.SelectedValue);

    public XlsxSheetPreview? Sheet { get => GetValue(SheetProperty); set => SetValue(SheetProperty, value); }
    private string _selectedAddress = "";
    private string _selectedValue = "";
    public string SelectedAddress => _selectedAddress;
    public string SelectedValue => _selectedValue;
    public bool OwnsSelection(XlsxSheetPreview? sheet) => sheet is not null && ReferenceEquals(Sheet, sheet) &&
        _selected is not null && IsEffectivelyVisible;

    private const int VisibleRows = 20;
    private const int VisibleColumns = 12;
    private const double CellWidth = 90;
    private readonly StackPanel _body = new() { Spacing = 2 };
    private readonly Dictionary<XlsxGridCell, Button> _cells = [];
    private XlsxGridCell? _selected;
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
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != SheetProperty) return;
        var navigation = Sheet?.Navigation;
        _rows = navigation is null ? [] : Enumerable.Range(1, navigation.RowCount).Where(navigation.IsVisibleRow).ToArray();
        _cols = navigation is null ? [] : Enumerable.Range(1, navigation.ColumnCount).Where(navigation.IsVisibleColumn).ToArray();
        _firstRow = _firstColumn = 0;
        _selected = navigation?.Select(new(1, 1));
        BuildCells();
        PublishSelection();
    }

    private void Select(XlsxGridCell? cell, bool takeFocus)
    {
        if (cell is null || Sheet?.Navigation is not { } navigation ||
            navigation.Select(cell.Value) != cell || !IsEffectivelyVisible) return;
        _selected = cell;
        var rowIndex = Array.IndexOf(_rows, cell.Value.Row);
        var colIndex = Array.IndexOf(_cols, cell.Value.Column);
        if (rowIndex < 0 || colIndex < 0) { _selected = null; PublishSelection(); return; }
        var previousRow = _firstRow;
        var previousColumn = _firstColumn;
        _firstRow = RetainVisibleIndex(_firstRow, rowIndex, VisibleRows);
        _firstColumn = RetainVisibleIndex(_firstColumn, colIndex, VisibleColumns);
        if (previousRow != _firstRow || previousColumn != _firstColumn) BuildCells();
        else RefreshSelection();
        PublishSelection();
        if (takeFocus)
        {
            if (_cells.TryGetValue(cell.Value, out var selectedButton)) selectedButton.BringIntoView();
            Focus();
        }
    }

    private void PublishSelection()
    {
        SetAndRaise(SelectedAddressProperty, ref _selectedAddress, _selected?.Address ?? "");
        SetAndRaise(SelectedValueProperty, ref _selectedValue,
            _selected is { } cell ? Sheet?.ValueAt(cell) ?? "" : "");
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
            header.Children.Add(Label(new XlsxGridCell(1, column).Address.TrimEnd('1'), CellWidth));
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

        static TextBlock Label(string text, double width) => new()
        {
            Text = text, Width = width, Height = 26, VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center, Classes = { "muted" }
        };
    }

    private void RefreshSelection()
    {
        if (Sheet?.Navigation is not { } navigation) return;
        foreach (var (address, cell) in _cells)
            cell.Classes.Set("selected", navigation.Anchor(address) == _selected);
    }

    private void OnGridKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || args.KeyModifiers != KeyModifiers.None || !IsEffectivelyVisible ||
            Sheet?.Navigation is not { } navigation || _selected is not { } current ||
            args.Source is not Visual source || !(ReferenceEquals(this, source) || this.IsVisualAncestorOf(source))) return;
        var delta = args.Key switch
        {
            Key.Up => (-1, 0), Key.Down => (1, 0),
            Key.Left => (0, -1), Key.Right => (0, 1),
            _ => (0, 0)
        };
        if (delta == (0, 0)) return;
        args.Handled = true;
        Select(navigation.Move(current, delta.Item1, delta.Item2), takeFocus: true);
    }
}
