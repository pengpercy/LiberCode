using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private void InitializeDiffLine(object? sender, RoutedEventArgs args)
    {
        if (sender is not Grid row) return;
        row.DataContextChanged -= RefreshDiffLineCutNote;
        row.DataContextChanged += RefreshDiffLineCutNote;
        RefreshDiffLineCutNote(row, EventArgs.Empty);
    }

    private void RefreshDiffLineCutNote(object? sender, EventArgs args)
    {
        if (sender is not Grid row) return;
        // Keep ordinary rows at their original visual cost. Only clipped rows need a second line.
        if (row.Children.LastOrDefault() is StackPanel { Name: "DiffLineCutActions" } previous)
        {
            row.Children.Remove(previous);
            row.RowDefinitions.Clear();
        }
        if (row.DataContext is not DiffLine { CutNote: { } note } line) return;
        var copy = new Button
        {
            Name = "CopyCompleteDiffLine", Classes = { "ghost" }, FontSize = 11.5,
            Padding = new Thickness(4, 2), Content = UiText.T("复制整行"), Tag = line
        };
        copy.Click += CopyCompleteDiffLineClick;
        var actions = new StackPanel
        {
            Name = "DiffLineCutActions", Orientation = Orientation.Horizontal,
            Spacing = 6, Margin = new Thickness(4, 0, 10, 2),
            Children =
            {
                new TextBlock { Name = "DiffLineCutNote", Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 11.5, Text = note },
                copy
            }
        };
        row.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        row.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Grid.SetColumn(actions, 2);
        Grid.SetRow(actions, 1);
        row.Children.Add(actions);
    }

    private async void CopyCompleteDiffLineClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Tag: DiffLine line } button ||
            _workspace is not { } vm || TopLevel.GetTopLevel(this) is not Window owner ||
            button.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(parent => parent.Name == "DiffChangeFileRow")
                ?.DataContext is not DiffFileGroupViewModel file) return;
        bool Current() => ReferenceEquals(_workspace, vm) && ReferenceEquals(button.DataContext, line) &&
            this.IsVisualAncestorOf(button) && ReferenceEquals(TopLevel.GetTopLevel(button), owner) &&
            button.IsEffectivelyVisible && vm.OwnsDiffLineCopy(file, line);

        if (!Current()) return;
        args.Handled = true;
        button.IsEnabled = false;
        try
        {
            // No later disk read; never put a shortened value on the clipboard.
            if (!Current()) return;
            if (!GitHunkLinePreview.FitsClipboard(line.Source))
                button.Content = UiText.T("本行超过 1 MiB，未复制");
            else
            {
                bool copied;
                try { copied = await WriteInspectorClipboardAsync(owner, line.Source); }
                catch (Exception) { copied = false; }
                if (!Current()) return;
                button.Content = UiText.T(copied ? "已复制整行" : "复制失败，请重试");
            }
            await Task.Delay(1100);
        }
        finally
        {
            button.Content = UiText.T("复制整行");
            button.IsEnabled = true;
        }
    }
}
