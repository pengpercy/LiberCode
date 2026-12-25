using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private async void CopySourceRangeReviewClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button button || _workspace is not { } workspace ||
            TopLevel.GetTopLevel(this) is not Window owner) return;
        bool Mounted() => ReferenceEquals(_workspace, workspace) && ReferenceEquals(DataContext, workspace) &&
            button.IsEffectivelyVisible && CurrentSourceViewport() is not null && TopLevel.GetTopLevel(button) == owner;
        if (!Mounted()) return;
        try
        {
            if (!await workspace.CopySourceRangeReviewAsync(Mounted, text => WriteInspectorClipboardAsync(owner, text)) && Mounted())
                workspace.SourceRangeReviewStatus = UiText.T("无法复制评审备注。");
        }
        catch (Exception)
        {
            if (Mounted()) workspace.SourceRangeReviewStatus = UiText.T("无法复制评审备注。");
        }
    }

    private async void AttachSourcePatchReviewClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button button || _workspace is not { } workspace ||
            TopLevel.GetTopLevel(this) is not Window owner) return;
        bool Mounted() => ReferenceEquals(_workspace, workspace) && ReferenceEquals(DataContext, workspace) &&
            button.IsEffectivelyVisible && CurrentSourceViewport() is not null && TopLevel.GetTopLevel(button) == owner;
        if (Mounted()) await workspace.AttachSourcePatchReviewAsync(Mounted);
    }

    private void SourceLineReviewGutterLoaded(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: InspectorFileLine row } button) return;
        button.IsVisible = row.Number > 0;
        AutomationProperties.SetName(button, UiText.IsEnglish
            ? $"Add review comment to line {row.Number}"
            : $"为第 {row.Number} 行添加评审备注");
    }

    private void SourceLineReviewGutterClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: InspectorFileLine row } button ||
            !button.IsEffectivelyVisible || !FileLines.IsVisualAncestorOf(button) ||
            button.GetVisualParent() is not Grid grid ||
            CurrentSourceViewport() is null || _workspace is not { } workspace ||
            grid.Children.OfType<ContentControl>().SingleOrDefault(x => x.Name == "SourceLineReviewHost") is not { } host ||
            !workspace.TryOpenSourceLineReview(row)) return;
        MountSourceLineReview(host, workspace, row, focus: true);
    }

    private void SourceLineReviewHostLoaded(object? sender, RoutedEventArgs args)
    {
        // A surviving draft can be projected into fresh rows after reload, without stealing focus.
        if (sender is ContentControl { DataContext: InspectorFileLine row } host &&
            _workspace is { } workspace && workspace.HasSourceLineReview &&
            workspace.SourceLineReviewLine == row.Number)
            MountSourceLineReview(host, workspace, row, focus: false);
    }

    private void MountSourceLineReview(ContentControl host, MainWindowViewModel workspace, InspectorFileLine row, bool focus)
    {
        bool OwnsRow() => ReferenceEquals(_workspace, workspace) && ReferenceEquals(DataContext, workspace) &&
            ReferenceEquals(host.DataContext, row) && host.IsEffectivelyVisible && FileLines.IsVisualAncestorOf(host) &&
            CurrentSourceViewport() is not null && workspace.OwnsSourceLineReviewRow(row);
        if (!OwnsRow()) return;
        if (host.Content is StackPanel existing)
        {
            if (focus && existing.Children.OfType<TextBox>().FirstOrDefault() is { } active) active.Focus();
            return;
        }

        var editor = new TextBox
        {
            Name = "SourceLineReviewEditor", Text = workspace.SourceLineReviewText, MaxLength = 4000,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 65,
            PlaceholderText = UiText.T("撰写审查备注")
        };
        AutomationProperties.SetName(editor, UiText.T("撰写审查备注"));
        var cancel = new Button { Name = "CancelSourceLineReview", Content = UiText.T("取消"), Classes = { "ghost" } };
        var copy = new Button { Name = "CopySourceLineReview", Content = UiText.T("复制评审备注"), Classes = { "primary" } };
        var status = new TextBlock { Name = "SourceLineReviewStatus", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var panel = new StackPanel
        {
            Margin = new Thickness(0, 4, 8, 8), Spacing = 5,
            Children =
            {
                editor, status,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 6, Children = { cancel, copy }
                }
            }
        };
        void Retire()
        {
            workspace.PropertyChanged -= ReviewChanged;
            host.DetachedFromVisualTree -= HostDetached;
            host.DataContextChanged -= HostContextChanged;
            if (ReferenceEquals(host.Content, panel)) host.Content = null;
        }
        void ReviewChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(MainWindowViewModel.HasSourceLineReview) or nameof(MainWindowViewModel.SourceLineReviewLine))
            {
                if (!OwnsRow()) Retire();
            }
            else if (args.PropertyName == nameof(MainWindowViewModel.SourceLineReviewText) && OwnsRow() &&
                editor.Text != workspace.SourceLineReviewText)
                editor.Text = workspace.SourceLineReviewText;
        }
        void HostDetached(object? sender, VisualTreeAttachmentEventArgs args) => Retire();
        void HostContextChanged(object? sender, EventArgs args)
        {
            if (!OwnsRow()) Retire();
        }
        void Cancel()
        {
            if (!OwnsRow()) return;
            var gutter = (host.GetVisualParent() as Grid)?.Children.OfType<Button>().FirstOrDefault(x => x.Name == "SourceLineReviewGutter");
            workspace.CancelSourceLineReviewCommand.Execute(null);
            if (gutter is { IsEffectivelyVisible: true } && ReferenceEquals(gutter.DataContext, row) &&
                FileLines.IsVisualAncestorOf(gutter)) gutter.Focus();
        }
        editor.TextChanged += (_, _) =>
        {
            if (OwnsRow() && editor.Text is { } text && workspace.SourceLineReviewText != text)
                workspace.SourceLineReviewText = text;
        };
        editor.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape || !OwnsRow()) return;
            // An IME Escape dismisses its candidate, not the authored note.
            if (editor.GetVisualDescendants().OfType<TextPresenter>()
                    .Any(presenter => presenter.PreeditText is { Length: > 0 })) return;
            args.Handled = true;
            Cancel();
        };
        cancel.Click += (_, _) => Cancel();
        copy.Click += async (_, _) =>
        {
            if (!OwnsRow() || !copy.IsEnabled || TopLevel.GetTopLevel(this) is not Window window) return;
            copy.IsEnabled = false;
            status.Text = "";
            try
            {
                if (!await workspace.CopySourceLineReviewAsync(text => OwnsRow()
                        ? WriteInspectorClipboardAsync(window, text) : Task.FromResult(false)) && OwnsRow())
                    status.Text = UiText.T("无法复制评审备注。");
            }
            catch (Exception)
            {
                if (OwnsRow()) status.Text = UiText.T("无法复制评审备注。");
            }
            finally { if (OwnsRow()) copy.IsEnabled = true; }
        };
        workspace.PropertyChanged += ReviewChanged;
        host.DetachedFromVisualTree += HostDetached;
        host.DataContextChanged += HostContextChanged;
        host.Content = panel;
        if (focus)
            Dispatcher.UIThread.Post(() =>
            {
                if (OwnsRow() && ReferenceEquals(host.Content, panel)) editor.Focus();
            }, DispatcherPriority.Loaded);
    }
}
