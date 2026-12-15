using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceFlyout
{
    private sealed record EnvironmentOpening(Flyout Flyout, MainWindowViewModel Workspace, TextBlock Feedback);
    private sealed record EnvironmentRow(NewThreadExecutionEnvironmentChoice Route, Button Choice, Button Pin)
    {
        public bool Pinned { get; set; }
    }

    private bool OwnsExecutionEnvironmentOpening(StackPanel panel, EnvironmentOpening opening) =>
        ReferenceEquals(panel.Tag, opening) && opening.Flyout.IsOpen &&
        ReferenceEquals(Workspace, opening.Workspace) && opening.Workspace.IsNewThreadOpen &&
        opening.Workspace.CanChooseNewThreadExecutionEnvironment;

    private static StackPanel? ExecutionEnvironmentPanel(object? sender) =>
        sender is Flyout { Content: ScrollViewer { Content: StackPanel panel } } ? panel : null;

    private void PrepareExecutionEnvironmentChoices(object? sender, System.EventArgs args)
    {
        if (sender is not Flyout flyout || ExecutionEnvironmentPanel(flyout) is not { } panel) return;
        panel.Tag = null;
        panel.Children.Clear();
        if (Workspace is not { } workspace || !workspace.IsNewThreadOpen || !workspace.CanChooseNewThreadExecutionEnvironment)
            return;
        var feedback = new TextBlock
        {
            Name = "NewThreadExecutionEnvironmentPinFeedback", IsVisible = false,
            MaxWidth = 260, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        feedback.Classes.Add("muted");
        var opening = new EnvironmentOpening(flyout, workspace, feedback);
        panel.Tag = opening;
        bool? previousPin = null;
        foreach (var (route, pinned) in workspace.SnapshotExecutionEnvironmentChoices())
        {
            if (previousPin == true && !pinned)
                panel.Children.Add(new Separator { Name = "NewThreadExecutionEnvironmentPinDivider" });
            previousPin = pinned;

            var choice = new Button
            {
                Name = "NewThreadExecutionEnvironmentChoice", Content = route.Label, DataContext = route,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            };
            choice.Classes.Add("ghost");
            choice.Classes.Add("row");
            AutomationProperties.SetName(choice, route.Label);
            choice.Click += (_, _) =>
            {
                if (!OwnsExecutionEnvironmentOpening(panel, opening)) return;
                workspace.SelectNewThreadExecutionEnvironmentCommand.Execute(route);
                if (ReferenceEquals(workspace.NewThreadProject, route.Project)) flyout.Hide();
            };

            var pin = new Button { Name = "NewThreadExecutionEnvironmentPin", DataContext = route };
            pin.Classes.Add("ghost");
            pin.Classes.Add("tool");
            MarkEnvironmentPin(pin, route, pinned);
            var row = new EnvironmentRow(route, choice, pin) { Pinned = pinned };
            pin.Click += (_, _) =>
            {
                ToggleEnvironmentPin(panel, opening, row);
            };

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Tag = row };
            grid.Children.Add(choice);
            Grid.SetColumn(pin, 1);
            grid.Children.Add(pin);
            panel.Children.Add(grid);
        }
        panel.Children.Add(feedback);
    }

    private void FocusExecutionEnvironmentChoice(object? sender, System.EventArgs args)
    {
        if (sender is not Flyout flyout || ExecutionEnvironmentPanel(flyout) is not { } panel ||
            panel.Tag is not EnvironmentOpening opening || !ReferenceEquals(opening.Flyout, flyout)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!OwnsExecutionEnvironmentOpening(panel, opening)) return;
            var workspace = opening.Workspace;
            var rows = EnvironmentRows(panel);
            var match = rows.FirstOrDefault(row => ReferenceEquals(row.Route.Project, workspace.NewThreadProject));
            (match ?? rows.FirstOrDefault())?.Choice.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Input);
    }

    private static EnvironmentRow[] EnvironmentRows(Panel panel) =>
        panel.Children.OfType<Grid>().Select(grid => grid.Tag).OfType<EnvironmentRow>().ToArray();

    private static void MarkEnvironmentPin(Button pin, NewThreadExecutionEnvironmentChoice route, bool pinned)
    {
        pin.Content = pinned ? "★" : "☆";
        var name = string.Format(System.Globalization.CultureInfo.CurrentCulture,
            UiText.T(pinned ? "取消置顶 {0}" : "置顶 {0}"), route.Label);
        AutomationProperties.SetName(pin, name);
        ToolTip.SetTip(pin, name);
    }

    private void ToggleEnvironmentPin(StackPanel panel, EnvironmentOpening opening, EnvironmentRow row)
    {
        if (!OwnsExecutionEnvironmentOpening(panel, opening)) return;
        var rows = EnvironmentRows(panel);
        var desired = !row.Pinned;
        if (!rows.Any(candidate => ReferenceEquals(candidate, row))) return;
        var updated = opening.Workspace.TrySetExecutionEnvironmentPin(row.Route, desired, out var busy);
        opening.Feedback.IsVisible = !updated;
        opening.Feedback.Text = updated ? "" : UiText.T(busy
            ? "暂时无法保存置顶：设置正在被其他窗口使用。置顶未更改，请重试。"
            : "未能保存置顶。置顶未更改。");
        if (!updated) return;
        foreach (var sibling in rows.Where(sibling => sibling.Route.Host == row.Route.Host))
        {
            sibling.Pinned = desired;
            MarkEnvironmentPin(sibling.Pin, sibling.Route, desired);
        }
    }

    private void HandleExecutionEnvironmentKeys(object? sender, KeyEventArgs args)
    {
        if (sender is not StackPanel panel || panel.Tag is not EnvironmentOpening opening ||
            !OwnsExecutionEnvironmentOpening(panel, opening)) return;
        var rows = EnvironmentRows(panel);
        var focused = TopLevel.GetTopLevel(panel)?.FocusManager?.GetFocusedElement();
        var index = Array.FindIndex(rows, row => ReferenceEquals(row.Choice, focused) || ReferenceEquals(row.Pin, focused));
        if (index < 0) return;

        if (args.Key == Key.P && args.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift))
        {
            args.Handled = true;
            ToggleEnvironmentPin(panel, opening, rows[index]);
        }
        else if (args.KeyModifiers == KeyModifiers.None && args.Key is Key.Up or Key.Down)
        {
            args.Handled = true;
            var next = Math.Clamp(index + (args.Key == Key.Up ? -1 : 1), 0, rows.Length - 1);
            rows[next].Choice.Focus(NavigationMethod.Directional);
        }
    }
}
