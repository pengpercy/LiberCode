using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.Views;

/// <summary>Passively draws trusted structure, never HTML, embedded scripts, or linked resources.</summary>
internal sealed class MermaidAttachmentPreviewWindow : Window
{
    private Window? _expanded;

    internal MermaidAttachmentPreviewWindow(string title, string source, ManagedMermaidFlowchart? graph)
    {
        Name = "MermaidAttachmentPreview";
        Title = title;
        Width = 730;
        Height = 525;
        MinWidth = 360;
        MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var discloseLiteral = graph is null && ManagedMermaidFlowchart.RequiresLiteralDisclosure(source);
        var root = new DockPanel { Margin = new Thickness(12) };
        var toggle = NamedButton("MermaidSourceToggle", "显示 Mermaid 源码");
        var expand = NamedButton("ExpandMermaidDiagram", "展开图表");
        var close = NamedButton("CloseMermaidAttachmentPreview", "关闭");
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7,
            Children = { toggle, expand, close }, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(commands, Dock.Top);
        root.Children.Add(commands);
        if (graph is null)
        {
            var note = new TextBlock { Name = "MermaidSourceOnlyNotice",
                Text = UiText.T(discloseLiteral ? "此图表包含不支持的标记。可以查看源码。" : "此图表语法暂不支持，仅显示源码。"),
                Classes = { "muted" },
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(note, Dock.Top);
            root.Children.Add(note);
        }

        var literal = new TextBox { Name = "MermaidAttachmentSource", Text = source, IsReadOnly = true,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        var rendered = graph is null ? null : Scroller(Drawing(graph, scale: 1));
        var panel = new Grid { Children = { literal } };
        if (rendered is not null) panel.Children.Insert(0, rendered);
        root.Children.Add(panel);
        Content = root;
        ShowSource(graph is null && !discloseLiteral);
        toggle.Click += (_, _) =>
        {
            ShowSource(!literal.IsVisible);
            if (discloseLiteral) literal.Focus();
        };
        expand.Click += async (_, _) =>
        {
            if (graph is null || literal.IsVisible || !IsVisible || _expanded is not null) return;
            var zoom = new Window
            {
                Name = "ExpandedMermaidDiagram", Title = title, Width = 1000, Height = 720,
                MinWidth = 400, MinHeight = 320, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var layout = new DockPanel { Margin = new Thickness(14) };
            var done = NamedButton("CloseExpandedMermaidDiagram", "关闭图表预览");
            DockPanel.SetDock(done, Dock.Top);
            layout.Children.Add(done);
            layout.Children.Add(Scroller(Drawing(graph, scale: 1.5)));
            zoom.Content = layout;
            done.Click += (_, _) => zoom.Close();
            AddEscapeClose(zoom);
            _expanded = zoom;
            try { await zoom.ShowDialog(this); }
            finally
            {
                if (ReferenceEquals(_expanded, zoom)) _expanded = null;
                if (IsVisible) expand.Focus();
            }
        };
        close.Click += (_, _) => Close();
        Closed += (_, _) => { if (_expanded is { IsVisible: true } child) child.Close(); };
        AddEscapeClose(this);

        void ShowSource(bool show)
        {
            literal.IsVisible = show;
            toggle.IsVisible = graph is not null || discloseLiteral && !show;
            expand.IsVisible = graph is not null && !show;
            if (rendered is not null) rendered.IsVisible = !show;
            SetLabel(toggle, show ? "显示渲染后的图表" : "显示 Mermaid 源码");
        }
    }

    private static Button NamedButton(string name, string label)
    {
        var button = new Button { Name = name };
        SetLabel(button, label);
        return button;
    }

    private static void SetLabel(Button button, string label)
    {
        var translated = UiText.T(label);
        button.Content = translated;
        AutomationProperties.SetName(button, translated);
    }

    private static void AddEscapeClose(Window window) => window.AddHandler(KeyDownEvent, (_, args) =>
    {
        if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
        {
            args.Handled = true;
            window.Close();
        }
    }, RoutingStrategies.Tunnel);

    private static ScrollViewer Scroller(Canvas canvas) => new()
    {
        Content = canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private static Canvas Drawing(ManagedMermaidFlowchart graph, double scale)
    {
        const double nodeWidth = 138, nodeHeight = 52, xStep = 202, yStep = 103, padding = 18;
        var cross = new Dictionary<int, int>();
        var points = new Dictionary<string, Rect>(StringComparer.Ordinal);
        var horiz = graph.Direction is MermaidFlowDirection.LeftRight or MermaidFlowDirection.RightLeft;
        var reverse = graph.Direction is MermaidFlowDirection.BottomTop or MermaidFlowDirection.RightLeft;
        var maxLayer = graph.Nodes.Max(node => node.Layer);
        foreach (var node in graph.Nodes)
        {
            var slot = cross.GetValueOrDefault(node.Layer);
            cross[node.Layer] = slot + 1;
            var layer = reverse ? maxLayer - node.Layer : node.Layer;
            points[node.Id] = new Rect((padding + (horiz ? layer : slot) * xStep) * scale,
                (padding + (horiz ? slot : layer) * yStep) * scale, nodeWidth * scale, nodeHeight * scale);
        }
        var canvas = new Canvas
        {
            Name = "MermaidAttachmentDrawing", Width = points.Values.Max(rect => rect.Right) + padding * scale,
            Height = points.Values.Max(rect => rect.Bottom) + padding * scale
        };
        AutomationProperties.SetName(canvas, UiText.T("Mermaid 图表"));
        foreach (var edge in graph.Edges)
        {
            var a = points[edge.From];
            var b = points[edge.To];
            var from = horiz ? new Point(reverse ? a.X : a.Right, a.Center.Y) : new Point(a.Center.X, reverse ? a.Y : a.Bottom);
            var to = horiz ? new Point(reverse ? b.Right : b.X, b.Center.Y) : new Point(b.Center.X, reverse ? b.Bottom : b.Y);
            AddLine(from, to);
            var angle = Math.Atan2(to.Y - from.Y, to.X - from.X);
            foreach (var offset in new[] { -0.52, 0.52 })
                AddLine(to, new(to.X - Math.Cos(angle + offset) * 8 * scale, to.Y - Math.Sin(angle + offset) * 8 * scale));
            if (edge.Label is { } text)
            {
                var label = new TextBlock { Text = text, FontSize = 10 * scale, MaxWidth = 84 * scale,
                    TextTrimming = TextTrimming.CharacterEllipsis };
                Canvas.SetLeft(label, (from.X + to.X) / 2);
                Canvas.SetTop(label, (from.Y + to.Y) / 2 - 16 * scale);
                canvas.Children.Add(label);
            }
        }
        foreach (var node in graph.Nodes)
        {
            var box = points[node.Id];
            var label = new TextBlock
            {
                Text = node.Label, FontSize = 13 * scale, TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10 * scale, 0)
            };
            Control visual;
            if (node.Shape == MermaidNodeShape.Diamond)
            {
                var polygon = new Polygon
                {
                    Points = [new(box.Width / 2, 0), new(box.Width, box.Height / 2), new(box.Width / 2, box.Height), new(0, box.Height / 2)],
                    StrokeThickness = 1.2 * scale
                };
                polygon[!Shape.FillProperty] = new DynamicResourceExtension("ComposerControlBrush");
                polygon[!Shape.StrokeProperty] = new DynamicResourceExtension("AccentBrush");
                visual = new Grid { Children = { polygon, label } };
            }
            else
            {
                var border = new Border
                {
                    BorderThickness = new Thickness(1.2 * scale),
                    CornerRadius = new CornerRadius((node.Shape == MermaidNodeShape.Rounded ? 16 : 4) * scale),
                    Child = label
                };
                border[!Border.BackgroundProperty] = new DynamicResourceExtension("ComposerControlBrush");
                border[!Border.BorderBrushProperty] = new DynamicResourceExtension("AccentBrush");
                visual = border;
            }
            visual.Width = box.Width;
            visual.Height = box.Height;
            AutomationProperties.SetName(visual, node.Label);
            Canvas.SetLeft(visual, box.X);
            Canvas.SetTop(visual, box.Y);
            canvas.Children.Add(visual);
        }
        return canvas;

        void AddLine(Point from, Point to)
        {
            var line = new Line { StartPoint = from, EndPoint = to, StrokeThickness = 1.5 * scale };
            line[!Shape.StrokeProperty] = new DynamicResourceExtension("AccentBrush");
            canvas.Children.Add(line);
        }
    }
}
