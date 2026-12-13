using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    private const string DisclosureOpen = "<details><summary>";
    private const string DisclosureSummaryEnd = "</summary>";
    private const string DisclosureClose = "</details>";
    private const int MaxDisclosureLines = 384;
    private const int MaxDisclosureChars = 48 * 1024;
    private bool InsideMarkdownDisclosure { get; init; }
    private int _pendingDisclosureLine = -1;

    private static bool IsDisclosureStart(string line) =>
        line.AsSpan().Trim().StartsWith(DisclosureOpen, StringComparison.Ordinal);

    // This is one allowlisted Markdown block, not an HTML parser or host.
    // Tags with attributes, arbitrary HTML, malformed/nested disclosures and
    // unclosed input continue through the existing literal-rendering path.
    private static bool TryReadDisclosure(string[] lines, int start, out string label, out string source, out int next)
    {
        label = source = "";
        next = start;
        var header = lines[start].AsSpan().Trim();
        if (!header.StartsWith(DisclosureOpen, StringComparison.Ordinal) ||
            !header.EndsWith(DisclosureSummaryEnd, StringComparison.Ordinal) ||
            header.Length <= DisclosureOpen.Length + DisclosureSummaryEnd.Length) return false;
        var summary = header[DisclosureOpen.Length..^DisclosureSummaryEnd.Length].Trim();
        if (summary.Length is 0 or > 200 || summary.IndexOfAny('<', '>') >= 0) return false;

        var chars = 0;
        LiberCode.Core.Orchestration.TranscriptMarkdown.CodeFence? fence = null;
        for (var row = start + 1; row < lines.Length && row - start <= MaxDisclosureLines; row++)
        {
            if (lines[row].Length > MaxDisclosureChars - chars - 1) return false;
            chars += lines[row].Length + 1;
            var line = lines[row].AsSpan().Trim();
            if (fence is { } activeFence)
            {
                if (LiberCode.Core.Orchestration.TranscriptMarkdown.IsClosingFence(lines[row], activeFence))
                    fence = null;
                continue;
            }
            if (line.SequenceEqual(DisclosureClose))
            {
                if (row == start + 1) return false;
                label = summary.ToString();
                source = string.Join('\n', lines, start + 1, row - start - 1);
                next = row + 1;
                return true;
            }
            if (line.StartsWith("<details", StringComparison.Ordinal)) return false;
            fence = LiberCode.Core.Orchestration.TranscriptMarkdown.ReadFence(lines[row]);
        }
        return false;
    }

    private Control BuildDisclosure(string label, string source)
    {
        var indicator = new TextBlock { Text = "▸", Width = 14 };
        var header = new MarkdownDisclosureToggle
        {
            Classes = { "ghost", "markdownDisclosureToggle" },
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(5, 2),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4,
                Children = { indicator, new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap } }
            }
        };
        AutomationProperties.SetName(header, label);
        var panel = new StackPanel { Spacing = 4, Children = { header } };
        MarkdownBody? rendered = null;
        header.IsCheckedChanged += (_, _) =>
        {
            var expanded = header.IsChecked == true;
            indicator.Text = expanded ? "▾" : "▸";
            if (expanded && rendered is null)
            {
                // Existing passive Markdown renderer: no URL, file chip, image
                // loading or provider action gets enabled by disclosure markup.
                rendered = new MarkdownBody
                {
                    InertAttachment = true, InsideMarkdownDisclosure = true, JoinGitLabProse = JoinGitLabProse,
                    Margin = new Thickness(19, 0, 0, 4), SourceText = source
                };
                foreach (var text in rendered._findBlocks)
                    text.IsTabStop = false; // text still selectable by pointer
                panel.Children.Add(rendered);
            }
            if (rendered is not null) rendered.IsVisible = expanded;
        };
        return panel;
    }

    private sealed class MarkdownDisclosureToggle : ToggleButton
    {
        protected override Type StyleKeyOverride => typeof(ToggleButton);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (!e.Handled && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                if (IsEffectivelyEnabled) IsChecked = IsChecked != true;
                return;
            }
            base.OnKeyDown(e);
        }
    }
}
