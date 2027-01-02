using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using LiberCode.Core.Preview;

namespace LiberCode.Controls;

/// <summary>Passive native text, grids and admitted cached PNGs; source selection and editing remain separate.</summary>
public sealed class InspectorStaticHtml : UserControl
{
    public static readonly StyledProperty<StaticHtmlDocument?> DocumentProperty =
        AvaloniaProperty.Register<InspectorStaticHtml, StaticHtmlDocument?>(nameof(Document));
    public StaticHtmlDocument? Document { get => GetValue(DocumentProperty); set => SetValue(DocumentProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != DocumentProperty) return;
        if (Document is not { } document) { Content = null; return; }
        var body = new StackPanel { Spacing = 6, Margin = new Thickness(6) };
        foreach (var block in document.Blocks)
        {
            if (block is StaticHtmlTable table)
            {
                var grid = new Grid();
                grid.Classes.Add("static-html-table");
                for (var r = 0; r < table.Rows.Count; r++) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                for (var c = 0; c < table.Rows[0].Count; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
                for (var r = 0; r < table.Rows.Count; r++)
                    for (var c = 0; c < table.Rows[r].Count; c++)
                    {
                        var border = new Border { Child = Text(table.Rows[r][c]), Padding = new Thickness(5),
                            BorderThickness = new Thickness(0.5), BorderBrush = Brushes.Gray };
                        border.Classes.Add("static-html-cell");
                        Grid.SetRow(border, r); Grid.SetColumn(border, c); grid.Children.Add(border);
                    }
                body.Children.Add(grid);
            }
            else if (block is StaticHtmlOrderedList list)
                foreach (var item in list.Items) body.Children.Add(Text(item));
            else if (block is StaticHtmlHeading heading)
            {
                var title = Text(heading.Text);
                title.FontSize = 18;
                title.FontWeight = FontWeight.SemiBold;
                title.Classes.Add("static-html-heading");
                AutomationProperties.SetHeadingLevel(title, 1);
                AutomationProperties.SetName(title, heading.Text);
                body.Children.Add(title);
            }
            else if (block is StaticHtmlText text) body.Children.Add(Text(text.Text));
            else if (block is StaticHtmlPng png)
                body.Children.Add(new InspectorDocxPngImage
                {
                    Preview = png.Image, IsHitTestVisible = false, Focusable = false,
                    MaxWidth = 640, MaxHeight = 320, Stretch = Stretch.Uniform
                });
        }
        Content = body;
    }

    private static TextBlock Text(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap };
}
