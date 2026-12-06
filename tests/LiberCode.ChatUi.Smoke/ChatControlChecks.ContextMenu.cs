using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ContextMenuSurface()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("context-fixture", "Fixture", "Fixture conversation", Selection);
        engine.AppendTurn(thread.ThreadId, "Right-click the fixture text", "Reply", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var sidebar = new WorkspaceSidebar { DataContext = workspace };
        var timeline = new MessagesTimeline { DataContext = workspace };
        Grid.SetColumn(timeline, 1);
        var layout = new Grid { ColumnDefinitions = new("250,*"), Children = { sidebar, timeline } };
        var window = new Window { Width = 1000, Height = 690, Content = layout, RequestedThemeVariant = ThemeVariant.Light };
        window.Show();
        try
        {
            Pump(245);
            var text = timeline.GetVisualDescendants().OfType<FindTextBlock>().Single(block =>
                block.IsEffectivelyVisible && block.Text == "Right-click the fixture text");
            var row = sidebar.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                button.Classes.Contains("threadRow") && button.DataContext is ThreadRow);

            RightClick(text);
            var chatMenu = OpenMenu();
            Require(ReferenceEquals(text.ContextMenu, chatMenu), "right-click opens the actual conversation text menu");
            CheckChrome(chatMenu, Color.Parse("#C9C9CF"));
            CloseFromKeyboard(chatMenu);

            window.RequestedThemeVariant = ThemeVariant.Dark;
            Pump(125);
            RightClick(row);
            var rowMenu = OpenMenu();
            Require(!ReferenceEquals(rowMenu, chatMenu), "sidebar right-click opens its actual dynamically constructed menu");
            CheckChrome(rowMenu, Color.Parse("#515155"));

            var parent = rowMenu.Items.OfType<MenuItem>().First(item => item.Items.Count > 0);
            parent.IsSubMenuOpen = true;
            Pump(120);
            var popup = parent.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_Popup");
            var submenu = popup.Child as Border ?? throw new InvalidOperationException("No submenu surface.");
            Require(popup.IsOpen && submenu.BorderThickness == new Thickness(1) && submenu.Margin.Left >= 12 &&
                    submenu.BoxShadow.Count > 0 && (submenu.BorderBrush as ISolidColorBrush)?.Color == Color.Parse("#515155"),
                "nested sidebar menu uses the same themed border and reserved shadow pixels");
            parent.IsSubMenuOpen = false;
            CloseFromKeyboard(rowMenu);
        }
        finally { window.Close(); }
        Console.WriteLine("Context menus: chat and sidebar / light and dark / reserved shadow / submenu / Escape");

        void RightClick(Control target)
        {
            var center = Center(target, window);
            window.MouseMove(center);
            window.MouseDown(center, MouseButton.Right);
            window.MouseUp(center, MouseButton.Right);
            Pump(140);
        }

        ContextMenu OpenMenu() => window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single();

        static void CheckChrome(ContextMenu menu, Color expected)
        {
            var border = menu.GetVisualChildren().OfType<Border>().Single();
            var reservedLeft = Math.Max(menu.Margin.Left, border.Margin.Left);
            var reservedBottom = Math.Max(menu.Margin.Bottom, border.Margin.Bottom);
            Require(menu.IsOpen && reservedLeft >= 12 && reservedBottom >= 12 &&
                    border.BorderThickness == new Thickness(1) && border.BoxShadow.Count > 0 &&
                    (border.BorderBrush as ISolidColorBrush)?.Color == expected,
                "actual Fluent2 popup has the theme's one-pixel border, shadow and enough unclipped client margin");
            if (TopLevel.GetTopLevel(menu) is PopupRoot host)
                Require(host.Background is null or ISolidColorBrush { Color.A: 0 },
                    "native popup host keeps the client shadow in transparent space");
        }

        void CloseFromKeyboard(ContextMenu menu)
        {
            var host = TopLevel.GetTopLevel(menu) ?? window;
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(145);
            Require(!menu.IsOpen, "Escape still closes the context menu");
        }
    }
}
