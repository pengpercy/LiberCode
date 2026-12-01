using Avalonia;
using Avalonia.Controls;

namespace LiberCode.Views;

public partial class TerminalDrawer : UserControl
{
    public static readonly StyledProperty<double> DrawerHeightProperty =
        AvaloniaProperty.Register<TerminalDrawer, double>(nameof(DrawerHeight), 220);

    public double DrawerHeight
    {
        get => GetValue(DrawerHeightProperty);
        set => SetValue(DrawerHeightProperty, value);
    }

    private bool _fillAvailableSpace;
    public bool FillAvailableSpace
    {
        get => _fillAvailableSpace;
        set
        {
            _fillAvailableSpace = value;
            SetAndRaise(ContentHeightProperty, ref _contentHeight, value ? double.NaN : DrawerHeight);
        }
    }

    public static readonly DirectProperty<TerminalDrawer, double> ContentHeightProperty =
        AvaloniaProperty.RegisterDirect<TerminalDrawer, double>(nameof(ContentHeight), drawer => drawer.ContentHeight);
    private double _contentHeight = 220;
    public double ContentHeight => _contentHeight;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DrawerHeightProperty && !FillAvailableSpace)
            SetAndRaise(ContentHeightProperty, ref _contentHeight, DrawerHeight);
    }

    public TerminalDrawer() => InitializeComponent();
}
