using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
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

    public static readonly StyledProperty<string> SourceTextProperty =
        AvaloniaProperty.Register<MarkdownBody, string>(nameof(SourceText), "");

    public static readonly StyledProperty<string?> FindQueryProperty =
        AvaloniaProperty.Register<MarkdownBody, string?>(nameof(FindQuery));

    private readonly List<FindTextBlock> _findBlocks = [];
    private (int First, int Last)? _selectedBlocks;

    internal bool HasBlockSelection => _selectedBlocks is not null;

    internal bool CanCopyBlockSelection
    {
        get
        {
            if (_selectedBlocks is not { } range) return false;
            for (var index = range.First; index <= range.Last; index++)
                if (_findBlocks[index].CanCopy) return true;
            return false;
        }
    }

    internal bool ExtendSelection(FindTextBlock anchor, int start, Point position)
    {
        if (_findBlocks.Count < 2 || anchor.TranslatePoint(default, this) is not { } origin) return false;
        if (!HasBlockSelection && new Rect(origin, anchor.Bounds.Size).Contains(position)) return false;

        var nearest = FindNearestBlock(position);
        if (nearest is null || (!HasBlockSelection && ReferenceEquals(nearest, anchor))) return false;
        var end = this.TranslatePoint(position, nearest);
        if (end is null) return false;
        SelectBlocks(_findBlocks.IndexOf(anchor), start, _findBlocks.IndexOf(nearest), nearest.OffsetAt(end.Value));
        return true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        // Text blocks already handle their own presses. Start a drag from the nearest block in the gaps.
        if (!e.Handled && e.Pointer.Type == PointerType.Mouse &&
            e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
            FindNearestBlock(e.GetPosition(this))?.BeginSelectionFromGap(e);
    }

    private FindTextBlock? FindNearestBlock(Point position)
    {
        FindTextBlock? nearest = null;
        var distance = double.PositiveInfinity;
        foreach (var block in _findBlocks)
        {
            if (block.TranslatePoint(default, this) is not { } topLeft) continue;
            var bounds = new Rect(topLeft, block.Bounds.Size);
            var dx = Math.Max(0, Math.Max(bounds.X - position.X, position.X - bounds.Right));
            var dy = Math.Max(0, Math.Max(bounds.Y - position.Y, position.Y - bounds.Bottom));
            var squaredDistance = dx * dx + dy * dy;
            if (squaredDistance >= distance) continue;
            nearest = block;
            distance = squaredDistance;
            if (distance == 0) break;
        }

        return nearest;
    }

    internal void SelectAllBlocks()
    {
        if (_findBlocks.Count > 0)
            SelectBlocks(0, 0, _findBlocks.Count - 1, _findBlocks[^1].TextLength);
    }

    private void SelectBlocks(int anchor, int start, int extent, int end)
    {
        if (anchor > extent) (anchor, start, extent, end) = (extent, end, anchor, start);
        var previous = _selectedBlocks ?? (anchor, extent);
        _selectedBlocks = (anchor, extent);

        // Formatters and embedded controls keep their own layouts. Paint a single range across them in reading order.
        for (var index = Math.Min(previous.First, anchor); index <= Math.Max(previous.Last, extent); index++)
        {
            var block = _findBlocks[index];
            if (index < anchor || index > extent)
                block.ClearSelection();
            else
            {
                block.SetCurrentValue(SelectableTextBlock.SelectionStartProperty, index == anchor ? start : 0);
                block.SetCurrentValue(SelectableTextBlock.SelectionEndProperty, index == extent ? end : block.TextLength);
            }
        }
    }

    internal void ClearBlockSelection()
    {
        if (_selectedBlocks is not { } range) return;
        _selectedBlocks = null;
        for (var index = range.First; index <= range.Last; index++)
            _findBlocks[index].ClearSelection();
    }

    internal void ClearUnfocusedSelection()
    {
        if (!IsKeyboardFocusWithin && !_findBlocks.Any(block => block.ContextMenu?.IsOpen == true))
            ClearBlockSelection();
    }

    internal string? CopyBlockSelection()
    {
        if (_selectedBlocks is not { } range) return null;
        var copied = new System.Text.StringBuilder();
        for (var index = range.First; index <= range.Last; index++)
        {
            var block = _findBlocks[index];
            var text = block.CopyText();
            if (copied.Length > 0 && (text.Length > 0 || index < range.Last)) copied.Append(block.SelectionSeparator);
            copied.Append(text);
        }
        return copied.ToString();
    }

    public string? FindQuery
    {
        get => GetValue(FindQueryProperty);
        set => SetValue(FindQueryProperty, value);
    }

    internal (FindTextBlock Text, Rect Bounds)? FindOccurrence(int occurrence)
    {
        foreach (var block in _findBlocks)
        {
            var offsets = block.FindOffsets();
            if (occurrence < offsets.Length) return (block, block.BoundsForOffset(offsets[occurrence]));
            occurrence -= offsets.Length;
        }
        return null;
    }

    public string SourceText
    {
        get => GetValue(SourceTextProperty);
        set => SetValue(SourceTextProperty, value);
    }

    public ChatTurnViewModel? Turn
    {
        get => GetValue(TurnProperty);
        set => SetValue(TurnProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TurnProperty || change.Property == SourceTextProperty)
        {
            ClearBlockSelection();
            _findBlocks.Clear();
            Content = Render(SourceText, Turn?.Record.ReferencedFiles ?? []);
        }
        else if (change.Property == FindQueryProperty)
        {
            // Updating find should paint the realized text again without rebuilding Markdown or file links.
            foreach (var block in _findBlocks) block.FindQuery = FindQuery;
        }
    }

    private StackPanel Render(string source, IReadOnlyList<InlineFileReference> files)
    {
        var body = new StackPanel { Spacing = 8, Classes = { "markdownTextSurface" } };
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
        var title = new TextBlock { Text = language == "csharp" ? "C#" : language.Length == 0 ? "代码" : language, FontSize = 11 };
        title.Classes.Add("muted");
        var copyIcon = new SymbolIcon { IconKey = "CopyIcon", Classes = { "icon" }, Width = 10, Height = 10 };
        var copy = new Button { Content = copyIcon, Width = 24, Height = 23, Padding = new Thickness(0), CornerRadius = new CornerRadius(5) };
        copy.Classes.Add("ghost");
        copy.Classes.Add("tool");
        ToolTip.SetTip(copy, UiText.T("复制代码"));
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
        var text = new FindTextBlock { SelectionOwner = this, FindQuery = FindQuery, Text = code, FontSize = 12, LineHeight = 18, TextWrapping = TextWrapping.Wrap };
        text.Classes.Add("mono");
        _findBlocks.Add(text);
        var content = new StackPanel { Spacing = 6, Children = { header, text } };
        var card = new Border { Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = content };
        card.Classes.Add("card");
        card[!Border.BackgroundProperty] = new DynamicResourceExtension("ComposerControlBrush");
        card[!Border.BorderBrushProperty] = new DynamicResourceExtension("DetailsBorderBrush");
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
                if (column > 0) text.SelectionSeparator = "\t";
                else if (row > 0) text.SelectionSeparator = "\n";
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
            if (items.Children.Count > 0) text.SelectionSeparator = "\n";
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            items.Children.Add(row);
        }
        return items;
    }

    private FindTextBlock InlineText(string text, IReadOnlyList<InlineFileReference> files)
    {
        var block = new FindTextBlock { SelectionOwner = this, FindQuery = FindQuery, TextWrapping = TextWrapping.Wrap, Inlines = new InlineCollection() };
        _findBlocks.Add(block);
        var plain = new System.Text.StringBuilder();
        var offset = 0;
        for (var index = 0; index < text.Length;)
        {
            var end = index;
            Inline? inline = null;
            string? inlineLabel = null;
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
                var file = ResolveFileReference(href, files);
                inline = file is not null ? new InlineUIContainer(new InlineFileChip { File = file })
                    : Uri.TryCreate(href, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
                        ? new InlineUIContainer(BuildWebLink(block, label, uri)) : new Run(label);
                if (inline is InlineUIContainer) inlineLabel = file is null ? label : InlineFileChip.DisplayLabel(file);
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
                offset += plain.Length;
                plain.Clear();
            }
            if (inlineLabel is not null) block.AddInlineLabel(offset, inlineLabel);
            block.Inlines!.Add(inline);
            offset += inline is Run run ? run.Text?.Length ?? 0 : 1;
            index = end;
        }
        if (plain.Length > 0)
            block.Inlines!.Add(new Run(plain.ToString()));
        return block;
    }

    private static InlineFileReference? ResolveFileReference(string href, IReadOnlyList<InlineFileReference> files)
    {
        var colon = href.LastIndexOf(':');
        var hasLine = colon > 0 && int.TryParse(href.AsSpan(colon + 1), out _);
        var path = hasLine ? href[..colon] : href;
        var file = files.FirstOrDefault(item => item.FullPath == path || item.FileName == path);
        return file is not null && hasLine ? file with { LineRange = "L" + href[(colon + 1)..] } : file;
    }

    private Button BuildWebLink(FindTextBlock paragraph, string label, Uri uri)
    {
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        text.Bind(TextBlock.FontFamilyProperty, paragraph.GetObservable(TextBlock.FontFamilyProperty));
        text.Bind(TextBlock.FontSizeProperty, paragraph.GetObservable(TextBlock.FontSizeProperty));
        text.Bind(TextBlock.FontWeightProperty, paragraph.GetObservable(TextBlock.FontWeightProperty));
        text[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("AccentBrush");
        var isPullRequest = label.StartsWith("PR #", StringComparison.OrdinalIgnoreCase);
        var isIssue = label.StartsWith("Issue #", StringComparison.OrdinalIgnoreCase);
        Control content = text;
        if (isPullRequest || isIssue)
        {
            var icon = new SymbolIcon
            {
                IconKey = isPullRequest ? "GitPullRequestIcon" : "IssueIcon",
                Classes = { "icon", "accent" },
                Width = 10,
                Height = 10,
                VerticalAlignment = VerticalAlignment.Center
            };
            content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { icon, text } };
        }
        var link = new InlineLinkButton(text)
        {
            Content = content, Padding = new Thickness(3, 1), Classes = { "ghost" },
            VerticalContentAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand)
        };
        link[!Button.ForegroundProperty] = new DynamicResourceExtension("AccentBrush");
        ToolTip.SetTip(link, uri.AbsoluteUri);
        ToolTip.SetShowDelay(link, 600);
        link.Click += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.DataContext is MainWindowViewModel workspace)
            {
                workspace.PreviewAddress = uri.AbsoluteUri;
                workspace.RefreshPreviewCommand.Execute(null);
                workspace.SelectInspectorTabCommand.Execute("Preview");
            }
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
