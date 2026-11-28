using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed class MarkdownBody : ContentControl
{
    public static readonly StyledProperty<ChatTurnViewModel?> TurnProperty =
        AvaloniaProperty.Register<MarkdownBody, ChatTurnViewModel?>(nameof(Turn));

    public ChatTurnViewModel? Turn
    {
        get => GetValue(TurnProperty);
        set => SetValue(TurnProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TurnProperty)
            Content = Turn is null ? null : Render(Turn.Record.AssistantMarkdown, Turn.Record.ReferencedFiles);
    }

    private StackPanel Render(string source, IReadOnlyList<InlineFileReference> files)
    {
        var body = new StackPanel { Spacing = 8 };
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        for (var lineIndex = 0; lineIndex < lines.Length;)
        {
            var line = lines[lineIndex].Trim();
            if (line.Length == 0)
            {
                lineIndex++;
                continue;
            }

            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                var language = line[3..].Trim();
                var code = new List<string>();
                while (++lineIndex < lines.Length && !lines[lineIndex].TrimStart().StartsWith("```", StringComparison.Ordinal))
                    code.Add(lines[lineIndex]);

                body.Children.Add(BuildCode(language, string.Join('\n', code)));
                lineIndex++;
            }
            else if (IsTableStart(lines, lineIndex))
            {
                body.Children.Add(BuildTable(lines, ref lineIndex, files));
            }
            else if (ListMarker(lines[lineIndex]) is not null)
            {
                body.Children.Add(BuildList(lines, ref lineIndex, files));
            }
            else if (HeadingLevel(line) is var level && level > 0)
            {
                var heading = InlineText(line[(level + 1)..], files);
                heading.FontSize = level == 1 ? 18 : 15;
                heading.FontWeight = FontWeight.SemiBold;
                heading.Margin = new Thickness(0, 5, 0, 0);
                body.Children.Add(heading);
                lineIndex++;
            }
            else
            {
                var paragraph = new List<string> { line };
                while (++lineIndex < lines.Length && !string.IsNullOrWhiteSpace(lines[lineIndex]) &&
                       !lines[lineIndex].TrimStart().StartsWith("```", StringComparison.Ordinal) &&
                       HeadingLevel(lines[lineIndex].Trim()) == 0 && ListMarker(lines[lineIndex]) is null && !IsTableStart(lines, lineIndex))
                    paragraph.Add(lines[lineIndex].Trim());
                body.Children.Add(InlineText(string.Join('\n', paragraph), files));
            }
        }

        return body;
    }

    private Control BuildCode(string language, string code)
    {
        var title = new TextBlock { Text = language == "csharp" ? "C#" : language.Length == 0 ? "代码" : language };
        title.Classes.Add("muted");
        var copy = new Button { Content = "复制", HorizontalAlignment = HorizontalAlignment.Right };
        copy.Classes.Add("ghost");
        copy.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(code);
                copy.Content = "已复制";
            }
        };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(title);
        Grid.SetColumn(copy, 1);
        header.Children.Add(copy);
        var text = new SelectableTextBlock { Text = code, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        text.Classes.Add("mono");
        var content = new StackPanel { Children = { header, text } };
        var card = new Border { Padding = new Thickness(10, 3, 10, 8), Child = content };
        card.Classes.Add("card");
        card[!Border.BackgroundProperty] = new DynamicResourceExtension("SubtleSurfaceBrush");
        return card;
    }

    private Control BuildTable(string[] lines, ref int index, IReadOnlyList<InlineFileReference> files)
    {
        var columns = SplitCells(lines[index]);
        var table = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", columns.Select(_ => "*"))) };
        AddRow(columns, isHeader: true);
        index += 2;
        while (index < lines.Length && lines[index].Contains('|') && SplitCells(lines[index]) is { Length: > 0 } cells)
        {
            AddRow(cells, isHeader: false);
            index++;
        }
        return table;

        void AddRow(string[] cells, bool isHeader)
        {
            var row = table.RowDefinitions.Count;
            table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var column = 0; column < columns.Length; column++)
            {
                var text = InlineText(column < cells.Length ? cells[column] : "", files);
                if (isHeader)
                    text.FontWeight = FontWeight.SemiBold;
                var cell = new Border
                {
                    Child = text,
                    Padding = new Thickness(8, 6),
                    BorderThickness = new Thickness(0, 0, 0, 1)
                };
                cell[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderHairlineBrush");
                Grid.SetColumn(cell, column);
                Grid.SetRow(cell, row);
                table.Children.Add(cell);
            }
        }
    }

    private Control BuildList(string[] lines, ref int index, IReadOnlyList<InlineFileReference> files)
    {
        var levels = new List<(int Indent, int? Number)>();
        var items = new StackPanel { Spacing = 4 };
        while (index < lines.Length && ListMarker(lines[index]) is { } item)
        {
            while (levels.Count > 0 && levels[^1].Indent > item.Indent)
                levels.RemoveAt(levels.Count - 1);
            if (levels.Count == 0 || levels[^1].Indent < item.Indent)
                levels.Add((item.Indent, item.Number));
            var previous = levels[^1].Number;
            int? number = item.Number is null ? null : previous ?? item.Number;
            levels[^1] = (item.Indent, number is < int.MaxValue ? number + 1 : number);
            var marker = number is null ? "•" : $"{number}.";
            var markersWidth = Math.Max(20, marker.Length * 9);
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions($"{markersWidth},*"),
                Margin = new Thickness((levels.Count - 1) * 19, 0, 0, 0)
            };
            row.Children.Add(new TextBlock { Text = marker, VerticalAlignment = VerticalAlignment.Top });
            var content = item.Text;
            while (++index < lines.Length && ListMarker(lines[index]) is null && !string.IsNullOrWhiteSpace(lines[index]) &&
                   lines[index].TakeWhile(char.IsWhiteSpace).Count() > item.Indent)
                content += "\n" + lines[index].Trim();
            var text = InlineText(content, files);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            items.Children.Add(row);
        }
        return items;
    }

    private TextBlock InlineText(string text, IReadOnlyList<InlineFileReference> files)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 21, Inlines = new InlineCollection() };
        var plain = new System.Text.StringBuilder();
        for (var index = 0; index < text.Length;)
        {
            var end = index;
            Inline? inline = null;
            if (text[index] == '`' && text.IndexOf('`', index + 1) is var codeEnd && codeEnd > index)
            {
                var code = new Run(text[(index + 1)..codeEnd]);
                code[!TextElement.FontFamilyProperty] = new DynamicResourceExtension("CodeFont");
                code[!TextElement.BackgroundProperty] = new DynamicResourceExtension("SubtleSurfaceBrush");
                inline = code;
                end = codeEnd + 1;
            }
            else if (text.AsSpan(index).StartsWith("**", StringComparison.Ordinal) &&
                     text.IndexOf("**", index + 2, StringComparison.Ordinal) is var boldEnd && boldEnd > index + 2)
            {
                inline = new Run(text[(index + 2)..boldEnd]) { FontWeight = FontWeight.SemiBold };
                end = boldEnd + 2;
            }
            else if (text[index] == '[' && text.IndexOf("](", index + 1, StringComparison.Ordinal) is var labelEnd && labelEnd > index &&
                     text.IndexOf(')', labelEnd + 2) is var linkEnd && linkEnd > labelEnd)
            {
                var label = text[(index + 1)..labelEnd];
                var href = text[(labelEnd + 2)..linkEnd];
                var file = files.FirstOrDefault(item => item.FullPath == href || item.FileName == href || item.FileName == label);
                inline = file is null ? new Run(label) : new InlineUIContainer(BuildFileLink(label, file));
                end = linkEnd + 1;
            }

            if (inline is null)
            {
                plain.Append(text[index++]);
                continue;
            }

            if (plain.Length > 0)
            {
                block.Inlines!.Add(new Run(plain.ToString()));
                plain.Clear();
            }
            block.Inlines!.Add(inline);
            index = end;
        }
        if (plain.Length > 0)
            block.Inlines!.Add(new Run(plain.ToString()));
        return block;
    }

    private Control BuildFileLink(string label, InlineFileReference file)
    {
        var name = new TextBlock
        {
            Text = file.LineRange is { Length: > 0 } ? $"{label} · {file.LineRange}" : label,
            TextDecorations = TextDecorations.Underline,
            FontSize = 12
        };
        name[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("InlineFileLinkBrush");
        var badgeText = new TextBlock { Text = file.FileTypeBadge, FontSize = 9, FontWeight = FontWeight.SemiBold };
        badgeText[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("InlineFileLinkBrush");
        var badge = new Border { Child = badgeText, CornerRadius = new CornerRadius(3), Padding = new Thickness(3, 0) };
        badge[!Border.BackgroundProperty] = new DynamicResourceExtension("SelectedRowBrush");
        var link = new Button
        {
            Padding = new Thickness(0, 1),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { badge, name } }
        };
        link.Classes.Add("ghost");
        var path = new TextBlock { Text = file.FullPath, TextWrapping = TextWrapping.Wrap, FontSize = 11 };
        path.Classes.Add("mono");
        var size = new TextBlock { Text = file.FileSizeLabel };
        size.Classes.Add("muted");
        ToolTip.SetTip(link, new StackPanel
        {
            Margin = new Thickness(10, 8), MaxWidth = 520, Spacing = 3, Children = { path, size }
        });
        ToolTip.SetPlacement(link, PlacementMode.Top);
        ToolTip.SetShowDelay(link, 180);
        link.Click += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.DataContext is MainWindowViewModel workspace)
                workspace.OpenFileInRightPanelCommand.Execute(file);
        };
        return link;
    }

    private static int HeadingLevel(string line)
    {
        var count = line.TakeWhile(character => character == '#').Count();
        return count is > 0 and <= 6 && line.Length > count && line[count] == ' ' ? count : 0;
    }

    private static bool IsTableStart(string[] lines, int index) => index + 1 < lines.Length &&
        lines[index].Contains('|') && SplitCells(lines[index]) is { Length: > 0 } headings &&
        SplitCells(lines[index + 1]) is { Length: > 0 } separators &&
        headings.Length == separators.Length && separators.All(cell => cell.Trim(':') is { Length: >= 3 } dashes && dashes.All(c => c == '-'));

    private static string[] SplitCells(string source)
    {
        var cells = new List<string>();
        var cell = new System.Text.StringBuilder();
        var code = false;
        var line = source.Trim();
        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];
            if (character == '\\' && index + 1 < line.Length && line[index + 1] == '|')
                cell.Append(line[++index]);
            else if (character == '|' && !code)
            {
                if (index != 0)
                    cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else
            {
                if (character == '`')
                    code = !code;
                cell.Append(character);
            }
        }
        if (line.Length > 0 && (line[^1] != '|' || cell.Length > 0))
            cells.Add(cell.ToString().Trim());
        return cells.ToArray();
    }

    private static (int Indent, int? Number, string Text)? ListMarker(string line)
    {
        var trimmed = line.TrimStart();
        var indent = line.Length - trimmed.Length;
        if (trimmed.Length < 3)
            return null;
        if ((trimmed[0] is '-' or '*' or '+') && trimmed[1] == ' ')
            return (indent, null, trimmed[2..]);
        var digits = trimmed.TakeWhile(char.IsAsciiDigit).Count();
        return digits > 0 && trimmed.Length > digits + 1 && trimmed[digits] is '.' or ')' && trimmed[digits + 1] == ' '
            && int.TryParse(trimmed.AsSpan(0, digits), out var number)
            ? (indent, number, trimmed[(digits + 2)..]) : null;
    }
}
