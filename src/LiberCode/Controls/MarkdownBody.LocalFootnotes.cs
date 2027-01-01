using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.VisualTree;
using LiberCode.ViewModels;
using static LiberCode.Core.Orchestration.TranscriptMarkdown;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    // The complete, owner-bound Files editor has its own local footnote scope.
    internal Func<bool>? OwnsLocalFootnotePreview { get; init; }
    internal bool EnableOwnedLocalInlineMath { get; init; }
    private LocalFootnoteRender? _localFootnotes;

    private const int LocalFootnoteLineLimit = 64;
    private const int LocalFootnoteTextLimit = 8192;
    private sealed record LocalFootnoteBlock(FootnoteDefinition Note, int After, string? Literal);

    private sealed class LocalFootnoteRender(Footnotes notes, string source, string[] lines,
        SettledFootnoteOwner? chatOwner = null, Func<bool>? prSummaryOwner = null)
    {
        public SettledFootnoteOwner? ChatOwner { get; } = chatOwner;
        public Func<bool>? PrSummaryOwner { get; } = prSummaryOwner;
        public Dictionary<int, LocalFootnoteBlock> Definitions { get; } = FootnoteBlocks(notes, source, lines);

        public ILookup<int, FootnoteReference> References { get; } = notes.References.ToLookup(note => note.Line);
        public IReadOnlyDictionary<int, LocalInlineMathLine> InlineMath { get; } = notes.LocalInlineMath;
        public IReadOnlyDictionary<int, LocalFootnoteTableRow> TableRows { get; } = notes.LocalTables;
        public Dictionary<int, FootnoteDefinition> DuplicateDefinitions { get; } =
            chatOwner is null && prSummaryOwner is null ? OrdinaryDuplicateDefinitions(notes, source, lines) : new();
        public Dictionary<string, (Border Body, Button Back)> Destinations { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<Button>> Origins { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Button> LastOrigin { get; } = new(StringComparer.Ordinal);
    }

    private static Dictionary<int, LocalFootnoteBlock> FootnoteBlocks(Footnotes notes, string source, string[] lines)
    {
        var referenced = notes.References.Select(reference => reference.Id).ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<int, LocalFootnoteBlock>();
        foreach (var note in notes.Definitions)
        {
            if (!referenced.Contains(note.Id) || note.Line < 0 || note.Line >= lines.Length) continue;
            var original = source.AsSpan(note.Source);
            if (original.IndexOfAny('\r', '\n') < 0)
            {
                result.Add(note.Line, new(note, note.Line + 1, null));
                continue;
            }
            if (original.Length > LocalFootnoteTextLimit) continue;

            // The Core UTF-16 span is the sole authority for the definition.
            // Corroborate it against the exact rendered physical rows before
            // absorbing any continuation; never infer from a neighboring block.
            var owned = SplitLines(original.ToString());
            if (owned.Length > LocalFootnoteLineLimit || note.Line + owned.Length > lines.Length) continue;
            var matches = true;
            for (var index = 0; index < owned.Length; index++)
            {
                var line = lines[note.Line + index].AsSpan();
                if (note.Line == 0 && index == 0 && !line.IsEmpty && line[0] == '\uFEFF') line = line[1..];
                if (!line.SequenceEqual(owned[index]))
                {
                    matches = false;
                    break;
                }
                if (index == 0) owned[index] = owned[index].Trim();
                else if (line.Trim(" \t").IsEmpty) owned[index] = "";
                else if (line.StartsWith("    ", StringComparison.Ordinal)) owned[index] = owned[index][4..];
                else if (line[0] == '\t') owned[index] = owned[index][1..];
                else
                {
                    matches = false;
                    break;
                }
            }
            if (matches) result.Add(note.Line, new(note, note.Line + owned.Length, string.Join('\n', owned)));
        }
        return result;
    }

    private static Dictionary<int, FootnoteDefinition> OrdinaryDuplicateDefinitions(Footnotes notes,
        string source, string[] lines)
    {
        var result = new Dictionary<int, FootnoteDefinition>();
        foreach (var duplicate in notes.DuplicateDefinitions)
        {
            var row = duplicate.Line;
            if (duplicate.Column != 0 || (uint)row >= (uint)lines.Length ||
                row > 0 && !string.IsNullOrWhiteSpace(lines[row - 1]) ||
                row + 1 < lines.Length && !string.IsNullOrWhiteSpace(lines[row + 1])) continue;
            var raw = source.AsSpan(duplicate.Source);
            if (raw.Length > LocalFootnoteTextLimit || raw.IndexOfAny('\r', '\n') >= 0 ||
                !raw.SequenceEqual(lines[row])) continue;
            var marker = source.AsSpan(duplicate.Marker);
            if (raw.Length <= marker.Length + 1 || raw[marker.Length] != ':') continue;
            var body = raw[(marker.Length + 1)..].Trim();
            // Suppress only plain single-line duplicate prose. Unknown or
            // interactive/structured content remains visible rather than
            // disappearing as a side effect of a definition collision.
            if (body.IsEmpty) continue;
            var ordinary = true;
            foreach (var ch in body)
                if (!char.IsLetterOrDigit(ch) && ch is not (' ' or '.' or ',' or '!' or '?'))
                { ordinary = false; break; }
            if (ordinary) result.Add(row, duplicate);
        }
        return result;
    }

    private bool IsRenderedLocalDuplicateFootnote(LocalFootnoteRender render, int line) =>
        OwnsLocalFootnotePreview is not null && render.ChatOwner is null && render.PrSummaryOwner is null &&
        render.DuplicateDefinitions.TryGetValue(line, out var duplicate) &&
        render.Destinations.ContainsKey(duplicate.Id) &&
        render.Origins.TryGetValue(duplicate.Id, out var origins) && origins.Count > 0;

    private FindTextBlock FootnoteLiteral(string text)
    {
        // Definition continuations are text only: no Markdown link, image,
        // disclosure, code or task handling can be invoked from this block.
        var body = new FindTextBlock
        {
            SelectionOwner = this, FindQuery = FindQuery, Text = text,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "markdownProse" }
        };
        _findBlocks.Add(body);
        return body;
    }

    private bool CurrentFootnoteTarget(Control control, LocalFootnoteRender render) =>
        ReferenceEquals(_localFootnotes, render) &&
        (render.ChatOwner is { } owner ? OwnsSettledFootnote(owner)
            : render.PrSummaryOwner is { } prOwner ? OwnsRenderedPrSummaryFootnote(prOwner)
            : OwnsLocalFootnotePreview?.Invoke() == true) &&
        control.IsEffectivelyVisible && ReferenceEquals(control.FindAncestorOfType<MarkdownBody>(), this);

    private Control LocalFootnoteDefinition(LocalFootnoteRender render, FootnoteDefinition note,
        FindTextBlock definition)
    {
        var back = new Button
        {
            Classes = { "file-markdown-footnote-back" }, Content = "↩", Padding = new Thickness(4, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        var label = (UiText.IsEnglish ? "Return to footnote reference " : "返回脚注引用 ") + note.Id;
        AutomationProperties.SetName(back, label);
        ToolTip.SetTip(back, label);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        grid.Children.Add(definition);
        Grid.SetColumn(back, 1);
        grid.Children.Add(back);
        var border = new Border { Classes = { "file-markdown-footnote-definition" }, Child = grid };
        render.Destinations.Add(note.Id, (border, back));
        back.Click += (_, _) =>
        {
            if (!CurrentFootnoteTarget(back, render) ||
                !render.Origins.TryGetValue(note.Id, out var origins)) return;
            var origin = render.LastOrigin.GetValueOrDefault(note.Id) ?? origins.FirstOrDefault();
            if (origin is null || !CurrentFootnoteTarget(origin, render)) return;
            origin.Focus();
            origin.BringIntoView();
        };
        return border;
    }

    private IReadOnlyDictionary<int, FootnoteReference>? MapLocalFootnoteReferences(string[] lines,
        int first, int after)
    {
        if (_localFootnotes is not { } render) return null;
        Dictionary<int, FootnoteReference>? result = null;
        var offset = 0;
        for (var row = first; row < after; row++)
        {
            var line = lines[row].AsSpan();
            var left = line.Length - line.TrimStart().Length;
            var length = line.Trim().Length;
            foreach (var reference in render.References[row])
            {
                var col = reference.Column - left;
                if (col < 0 || col + reference.Id.Length + 3 > length ||
                    !render.Definitions.Values.Any(block => block.Note.Id == reference.Id)) continue;
                (result ??= new()).Add(offset + col, reference);
            }
            offset += length + 1;
        }
        return result;
    }

    private IReadOnlyDictionary<int, FootnoteReference>? MapLocalFootnoteTableCellReferences(
        string[] lines, int row, string[] cells, int column)
    {
        if (!InertAttachment || EnableOwnedLocalInlineMath || OwnsLocalFootnotePreview is null ||
            _localFootnotes is not { ChatOwner: null, PrSummaryOwner: null } render ||
            !render.TableRows.TryGetValue(row, out var source) || !string.Equals(lines[row], source.Source, StringComparison.Ordinal) ||
            source.Cells.Count != cells.Length || (uint)column >= (uint)cells.Length ||
            !source.Cells.Select(cell => cell.Text).SequenceEqual(cells, StringComparer.Ordinal)) return null;
        var exact = source.Cells[column];
        Dictionary<int, FootnoteReference>? result = null;
        foreach (var reference in render.References[row])
        {
            var offset = reference.Column - exact.Column;
            if (offset < 0 || offset + reference.Id.Length + 3 > exact.Text.Length ||
                !exact.Text.AsSpan(offset).StartsWith("[^" + reference.Id + "]", StringComparison.OrdinalIgnoreCase) ||
                !render.Definitions.Values.Any(block => block.Note.Id == reference.Id)) continue;
            (result ??= new()).Add(offset, reference);
        }
        return result;
    }

    private Inline CreateLocalFootnoteReference(LocalFootnoteRender render, FootnoteReference reference)
    {
        var button = new Button
        {
            Classes = { "file-markdown-footnote-ref" }, Content = "[" + reference.Number + "]",
            FontSize = 11, Padding = new Thickness(3, 0), VerticalAlignment = VerticalAlignment.Center
        };
        var label = (UiText.IsEnglish ? "Go to footnote " : "跳到脚注 ") + reference.Id;
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
        if (!render.Origins.TryGetValue(reference.Id, out var origins))
            render.Origins.Add(reference.Id, origins = []);
        origins.Add(button);
        button.Click += (_, _) =>
        {
            if (!CurrentFootnoteTarget(button, render) ||
                !render.Destinations.TryGetValue(reference.Id, out var target) ||
                !CurrentFootnoteTarget(target.Body, render) || !CurrentFootnoteTarget(target.Back, render)) return;
            render.LastOrigin[reference.Id] = button;
            target.Back.Focus();
            target.Body.BringIntoView();
        };
        return new InlineUIContainer(button);
    }
}
