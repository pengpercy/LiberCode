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
    // Only the complete, owner-bound Files editor preview opts into footnotes.
    internal Func<bool>? OwnsLocalFootnotePreview { get; init; }
    private LocalFootnoteRender? _localFootnotes;

    private sealed class LocalFootnoteRender(Footnotes notes, string source)
    {
        // The sectioned/virtualized renderer and multiline definitions are not
        // supported here; leave their unchanged text representation alone.
        public Dictionary<int, FootnoteDefinition> Definitions { get; } = notes.Definitions
            .Where(note => notes.References.Any(reference => reference.Id == note.Id)
                && source.AsSpan(note.Source).IndexOfAny('\r', '\n') < 0)
            .ToDictionary(note => note.Line);

        public ILookup<int, FootnoteReference> References { get; } = notes.References.ToLookup(note => note.Line);
        public Dictionary<string, (Border Body, Button Back)> Destinations { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<Button>> Origins { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Button> LastOrigin { get; } = new(StringComparer.Ordinal);
    }

    private bool CurrentFootnoteTarget(Control control, LocalFootnoteRender render) =>
        ReferenceEquals(_localFootnotes, render) && OwnsLocalFootnotePreview?.Invoke() == true &&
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
                    !render.Definitions.Values.Any(note => note.Id == reference.Id)) continue;
                (result ??= new()).Add(offset + col, reference);
            }
            offset += length + 1;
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
