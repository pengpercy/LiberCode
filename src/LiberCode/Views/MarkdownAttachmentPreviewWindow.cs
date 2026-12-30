using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

internal sealed class MarkdownAttachmentPreviewWindow : Window
{
    private readonly MarkdownBody _body;
    private readonly TextBox _source;
    private readonly TextBox _find;
    private readonly TextBlock _count;
    private readonly StackPanel _findRow;
    private readonly Button _toggle;
    private int _current;
    private int _revision;

    internal MarkdownAttachmentPreviewWindow(string title, string markdown)
    {
        Name = "MarkdownAttachmentPreview";
        Title = title;
        Width = 760;
        Height = 550;
        MinWidth = 360;
        MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(12) };
        _toggle = new Button { Name = "MarkdownSourceToggle", Content = UiText.T("显示 Markdown 源码") };
        AutomationProperties.SetName(_toggle, (string)_toggle.Content!);
        DockPanel.SetDock(_toggle, Dock.Top);
        root.Children.Add(_toggle);
        _find = new TextBox { Name = "MarkdownFileFind", MinWidth = 200, MaxLength = 160, PlaceholderText = UiText.T("在文件中查找") };
        AutomationProperties.SetName(_find, UiText.T("在文件中查找"));
        _count = new TextBlock { Name = "MarkdownFindCount", VerticalAlignment = VerticalAlignment.Center };
        _findRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Margin = new Thickness(0, 8), IsVisible = false, Children = { _find, _count } };
        DockPanel.SetDock(_findRow, Dock.Top);
        root.Children.Add(_findRow);

        _body = new MarkdownBody
        {
            Name = "AttachmentMarkdownBody", InertAttachment = true, RenderSavedAttachmentHardBreaks = true,
            SourceText = markdown
        };
        _source = new TextBox { Name = "AttachmentMarkdownSource", IsReadOnly = true, IsVisible = false,
            Text = markdown, TextWrapping = TextWrapping.Wrap };
        var rendered = new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 8, 0, 0) };
        root.Children.Add(new Grid { Children = { rendered, _source } });
        Content = root;

        _toggle.Click += (_, _) =>
        {
            DismissFind(restoreFocus: false);
            _source.IsVisible = !_source.IsVisible;
            _body.IsVisible = rendered.IsVisible = !_source.IsVisible;
            var label = UiText.T(_source.IsVisible ? "显示渲染后的 Markdown" : "显示 Markdown 源码");
            _toggle.Content = label;
            AutomationProperties.SetName(_toggle, label);
            _toggle.Focus();
        };
        _find.TextChanged += (_, _) => { if (_findRow.IsVisible) UpdateFind(0); };
        AddHandler(KeyDownEvent, HandleKeys, RoutingStrategies.Tunnel);
    }

    private void HandleKeys(object? sender, KeyEventArgs args)
    {
        if (args.Handled || args.Key is Key.ImeProcessed or Key.DeadCharProcessed) return;
        if (!_source.IsVisible && WorkspaceShortcutKeys.MatchesPrimary(args, "f"))
        {
            _findRow.IsVisible = true;
            _find.Focus();
            _find.SelectAll();
        }
        else if (_findRow.IsVisible && args.Key == Key.Escape) DismissFind(restoreFocus: true);
        else if (_findRow.IsVisible && _find.IsKeyboardFocusWithin && args.Key == Key.Enter &&
            args.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            UpdateFind(_current + (args.KeyModifiers == KeyModifiers.Shift ? -1 : 1));
        else return;
        args.Handled = true;
    }

    private void UpdateFind(int index)
    {
        var revision = ++_revision;
        _body.FindQuery = _find.Text?.Trim();
        var total = string.IsNullOrEmpty(_body.FindQuery) ? 0 : _body.CountFindOccurrences();
        _current = total == 0 ? 0 : (index % total + total) % total;
        _count.Text = total == 0 ? (string.IsNullOrEmpty(_body.FindQuery) ? "" : "0/0") :
            string.Create(CultureInfo.InvariantCulture, $"{_current + 1}/{total}");
        if (total > 0) Dispatcher.UIThread.Post(() =>
        {
            if (_revision == revision && IsVisible && _findRow.IsVisible && _body.FindOccurrence(_current) is { } match)
                match.Text.BringIntoView(match.Bounds);
        }, DispatcherPriority.Loaded);
    }

    private void DismissFind(bool restoreFocus)
    {
        ++_revision;
        _findRow.IsVisible = false;
        _find.Text = "";
        _body.FindQuery = null;
        _count.Text = "";
        _current = 0;
        if (restoreFocus) _toggle.Focus();
    }
}
