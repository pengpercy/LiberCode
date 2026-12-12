using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.Views;

internal sealed class SqliteAttachmentPreviewWindow : Window
{
    internal SqliteAttachmentPreviewWindow(string title, IReadOnlyList<OwnedSqlitePreviewTable> tables)
    {
        Name = "SqliteAttachmentPreview";
        Title = title;
        Width = 820;
        Height = 540;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var choices = new StackPanel { Spacing = 3, MinWidth = 180 };
        var popup = new Flyout { Content = new ScrollViewer { Content = choices, MaxHeight = 310 } };
        var picker = new Button { Name = "SqliteTablePicker", Flyout = popup };
        AutomationProperties.SetName(picker, UiText.T("数据表"));
        var grid = new Grid { Name = "SqlitePreviewGrid", ColumnSpacing = 14, RowSpacing = 4 };
        var dock = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(picker, Dock.Top);
        dock.Children.Add(picker);
        var notice = new TextBlock { Text = UiText.T("只读预览，最多显示每张表的前 32 行。"), Classes = { "muted" } };
        DockPanel.SetDock(notice, Dock.Bottom);
        dock.Children.Add(notice);
        dock.Children.Add(new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = dock;

        var options = new List<Button>();
        var selected = 0;
        var revision = 0;
        var restoreFocus = false;
        for (var i = 0; i < tables.Count; i++)
        {
            var index = i;
            var option = new Button { Name = "SqliteTableOption", Content = Label(tables[index]) };
            option.Click += (_, _) =>
            {
                if (!popup.IsOpen) return;
                Select(index);
                restoreFocus = true;
                popup.Hide();
            };
            options.Add(option);
            choices.Children.Add(option);
        }

        popup.Opened += (_, _) =>
        {
            var visit = ++revision;
            restoreFocus = false;
            Dispatcher.UIThread.Post(() =>
            {
                if (popup.IsOpen && revision == visit && options.Count > 0) options[selected].Focus();
            }, DispatcherPriority.Input);
        };
        popup.Closed += (_, _) =>
        {
            var visit = ++revision;
            if (!restoreFocus) return;
            restoreFocus = false;
            Dispatcher.UIThread.Post(() =>
            {
                if (IsVisible && !popup.IsOpen && revision == visit) picker.Focus();
            }, DispatcherPriority.Input);
        };
        choices.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (!popup.IsOpen || args.KeyModifiers != KeyModifiers.None) return;
            if (args.Key == Key.Escape)
            {
                restoreFocus = true;
                popup.Hide();
                args.Handled = true;
                return;
            }
            if (args.Key is not (Key.Up or Key.Down)) return;
            var index = options.FindIndex(button => button.IsKeyboardFocusWithin);
            if (index < 0) return;
            var next = options[Math.Clamp(index + (args.Key == Key.Down ? 1 : -1), 0, options.Count - 1)];
            next.BringIntoView();
            next.Focus();
            args.Handled = true;
        }, RoutingStrategies.Tunnel);

        if (tables.Count > 0) Select(0);
        else { picker.Content = UiText.T("无可预览的数据表"); picker.IsEnabled = false; }

        static string Label(OwnedSqlitePreviewTable table) =>
            $"{table.Name} ({(table.RowCountCapped ? "≥" : "")}{table.RowCount} {(table.RowCount == 1 ? "row" : "rows")})";

        void Select(int index)
        {
            selected = index;
            var data = tables[index];
            picker.Content = Label(data);
            grid.Children.Clear();
            grid.RowDefinitions.Clear();
            grid.ColumnDefinitions.Clear();
            for (var column = 0; column < data.Columns.Length; column++)
                grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            for (var row = 0; row <= data.Rows.Length; row++)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var cells = row == 0 ? data.Columns : data.Rows[row - 1];
                for (var column = 0; column < cells.Length; column++)
                {
                    var cell = new TextBlock { Text = cells[column], MaxWidth = 350, TextTrimming = TextTrimming.CharacterEllipsis };
                    cell.Classes.Add(row == 0 ? "sqliteHeader" : "sqliteValue");
                    if (row == 0) cell.FontWeight = FontWeight.SemiBold;
                    Grid.SetRow(cell, row);
                    Grid.SetColumn(cell, column);
                    grid.Children.Add(cell);
                }
            }
        }
    }
}
