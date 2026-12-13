using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LiberCode.ViewModels;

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
            SetAndRaise(TopBorderThicknessProperty, ref _topBorderThickness, value ? new Thickness(0) : new Thickness(0, 1, 0, 0));
        }
    }

    public static readonly DirectProperty<TerminalDrawer, double> ContentHeightProperty =
        AvaloniaProperty.RegisterDirect<TerminalDrawer, double>(nameof(ContentHeight), drawer => drawer.ContentHeight);
    private double _contentHeight = 220;
    public double ContentHeight => _contentHeight;

    public static readonly DirectProperty<TerminalDrawer, Thickness> TopBorderThicknessProperty =
        AvaloniaProperty.RegisterDirect<TerminalDrawer, Thickness>(nameof(TopBorderThickness), drawer => drawer.TopBorderThickness);
    private Thickness _topBorderThickness = new(0, 1, 0, 0);
    public Thickness TopBorderThickness => _topBorderThickness;

    public void FocusTerminal() => FocusTerminalPane(0);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DrawerHeightProperty && !FillAvailableSpace)
            SetAndRaise(ContentHeightProperty, ref _contentHeight, DrawerHeight);
    }

    public TerminalDrawer()
    {
        InitializeComponent();
        if (!OperatingSystem.IsLinux()) return;
        BindForegroundHint();
        var item = new MenuItem { Name = "OpenLocalLinuxPtyTerminal" };
        var menu = new ContextMenu { Items = { item } };
        menu.Opened += (_, _) => item.Header = UiText.T("新建 Linux PTY 终端…");
        item.Click += (_, _) => OpenLocalLinuxPtyTerminal();
        TerminalAddButton.ContextMenu = menu;
    }

    private async void OpenLocalLinuxPtyTerminal()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || DataContext is not MainWindowViewModel workspace) return;
        bool CurrentView() => IsEffectivelyVisible && owner.IsVisible && ReferenceEquals(TopLevel.GetTopLevel(this), owner) &&
            ReferenceEquals(DataContext, workspace);
        var status = await workspace.OpenLocalLinuxPtyTerminalAsync(CurrentView);
        if (status is null || !CurrentView()) return;

        var acknowledge = new Button
        {
            Content = UiText.T("确认"), IsDefault = true, IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var dialog = new Window
        {
            Title = UiText.T("Linux PTY 终端"), Width = 360, CanResize = false,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 12,
                Children = { new TextBlock { Text = status, TextWrapping = TextWrapping.Wrap }, acknowledge }
            }
        };
        acknowledge.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(owner);
    }
}
