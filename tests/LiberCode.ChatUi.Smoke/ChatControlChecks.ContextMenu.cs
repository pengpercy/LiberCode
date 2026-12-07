using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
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
            CheckHighlight(chatMenu.GetVisualChildren().OfType<Border>().Single(),
                chatMenu.Items.OfType<MenuItem>().First());
            CloseFromKeyboard(chatMenu);

            window.RequestedThemeVariant = ThemeVariant.Dark;
            Pump(125);
            RightClick(row);
            var rowMenu = OpenMenu();
            Require(!ReferenceEquals(rowMenu, chatMenu), "sidebar right-click opens its actual dynamically constructed menu");
            CheckChrome(rowMenu, Color.Parse("#515155"));
            CheckHighlight(rowMenu.GetVisualChildren().OfType<Border>().Single(),
                rowMenu.Items.OfType<MenuItem>().First());

            var parent = rowMenu.Items.OfType<MenuItem>().First(item => item.Items.Count > 0);
            parent.IsSubMenuOpen = true;
            Pump(120);
            var popup = parent.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_Popup");
            var submenu = popup.Child as Border ?? throw new InvalidOperationException("No submenu surface.");
            Require(popup.IsOpen && submenu.BorderThickness == new Thickness(1) && submenu.Margin.Left >= 12 &&
                    submenu.BoxShadow.Count > 0 && (submenu.BorderBrush as ISolidColorBrush)?.Color == Color.Parse("#515155"),
                "nested sidebar menu uses the same themed border and reserved shadow pixels");
            CheckHighlight(submenu, parent.Items.OfType<MenuItem>().First());
            parent.IsSubMenuOpen = false;
            CloseFromKeyboard(rowMenu);
        }
        finally { window.Close(); }
        Console.WriteLine("Context menus: widened highlights with stable content / chat, sidebar and submenu / light and dark / shadow / Escape");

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

        static void CheckHighlight(Border panel, MenuItem item)
        {
            var highlight = item.GetVisualDescendants().OfType<Border>().First(x => x.Name == "PART_LayoutRoot");
            var label = highlight.GetVisualDescendants().OfType<ContentPresenter>().Single(x => x.Name == "PART_HeaderPresenter");
            (double Left, double Right, double Label) Geometry()
            {
                var near = highlight.TranslatePoint(default, panel)!.Value.X;
                var far = highlight.TranslatePoint(new Point(highlight.Bounds.Width, 0), panel)!.Value.X;
                return (near, panel.Bounds.Width - far, label.TranslatePoint(default, panel)!.Value.X);
            }

            var updated = Geometry();
            Require(panel.Padding == new Thickness(2, 4) && highlight.Padding == new Thickness(10, 3, 14, 3),
                "panel and row padding compensate without changing vertical spacing");

            // Compare with the old spacing on the same realized Fluent2 popup. The
            // theme has additional chrome, so the visible inset is not just Padding.
            panel.SetCurrentValue(Border.PaddingProperty, new Thickness(4));
            item.SetCurrentValue(MenuItem.PaddingProperty, new Thickness(8, 3, 12, 3));
            Pump(100);
            var previous = Geometry();
            panel.ClearValue(Border.PaddingProperty);
            item.ClearValue(MenuItem.PaddingProperty);
            Require(Math.Abs(previous.Left - updated.Left - 2) < 0.6 &&
                    Math.Abs(previous.Right - updated.Right - 2) < 0.6,
                $"highlight extends two DIPs on each side: {previous} to {updated}");
            Require(Math.Abs(previous.Label - updated.Label) < 0.6,
                $"menu label remains aligned: {previous} to {updated}");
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
