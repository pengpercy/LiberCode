using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static async Task NativeCodeHighlightCache()
    {
        const string code = "const hot = 42;";
        const string cold = "const cold = 17;";
        const string language = "javascript";
        const string fence = "```javascript\n" + code + "\n```";
        var input = new TextBox { Text = "draft" };
        var stack = new StackPanel { Children = { input } };
        var window = new Window { Content = stack, Width = 550, Height = 460 };
        window.Show();
        try
        {
            Pump(140);
            Require(input.Focus(), "the draft owns focus before rendering");
            // Fill the production 128-entry budget. Only the native renderer can
            // promote the oldest entry before inserting the overflow item.
            var hot = MarkdownCodeHighlight.Tokenize(language, code);
            var old = MarkdownCodeHighlight.Tokenize(language, cold);
            for (var i = 0; i < 126; i++) MarkdownCodeHighlight.Tokenize(language, $"const seed = {i};");
            var first = new MarkdownBody { SourceText = fence };
            stack.Children.Add(first);
            Pump(150);
            static FindTextBlock Block(MarkdownBody body) => body.GetVisualDescendants().OfType<FindTextBlock>()
                .Single(item => item.IsEffectivelyVisible && item.Classes.Contains("markdownCodeText"));
            var original = Block(first);
            var keyword = original.Inlines!.OfType<Run>().Single(run => run.Text == "const");
            Require(hot.Count > 0 && keyword.Foreground is ISolidColorBrush && input.IsFocused,
                "a native highlighted fence mounted without moving focus");
            MarkdownCodeHighlight.Tokenize(language, "const overflow = 1;");
            Require(ReferenceEquals(hot, MarkdownCodeHighlight.Tokenize(language, code)) &&
                !ReferenceEquals(old, MarkdownCodeHighlight.Tokenize(language, cold)),
                "the real Markdown renderer promotes its lexical spans and evicts the colder fence");
            var second = new MarkdownBody { SourceText = fence };
            stack.Children.Add(second);
            Pump(150);
            var repeated = Block(second);
            var sibling = repeated.Inlines!.OfType<Run>().Single(run => run.Text == "const");
            Require(!ReferenceEquals(keyword, sibling) && input.IsFocused, "a hit shares neither UI runs nor focus");
            original.SelectAll();
            var dark = window.ActualThemeVariant != ThemeVariant.Dark;
            window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            Pump(160);
            var expected = Color.Parse(dark ? "#ff7b72" : "#a40e26");
            Require(original.SelectedText == code && string.IsNullOrEmpty(repeated.SelectedText) &&
                (keyword.Foreground as ISolidColorBrush)?.Color == expected &&
                (sibling.Foreground as ISolidColorBrush)?.Color == expected, "selection remains local, both fences honor the new theme");
            var copy = second.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("markdownCodeCopy"));
            Click(window, copy);
            Require(await window.Clipboard!.TryGetTextAsync() == code, "cached rendering still copies exactly the source");
            // 32 dense entries exceed the byte cap well before another 128 insertions.
            var dense = string.Concat(Enumerable.Repeat("const y = 1;\n", 700));
            for (var i = 0; i < 32; i++)
                Require(MarkdownCodeHighlight.Tokenize(language, dense + i).Count == MarkdownCodeHighlight.MaxStyledSpans,
                    "the byte-budget fixture reaches the ordinary span cap");
            Require(!ReferenceEquals(hot, MarkdownCodeHighlight.Tokenize(language, code)),
                "dense fences evict the previously mounted spans by aggregate weight");
            second.SourceText = fence.Replace("42", "43", StringComparison.Ordinal);
            Pump(150);
            Require(string.Concat(Block(second).Inlines!.OfType<Run>().Select(run => run.Text)) == "const hot = 43;" &&
                string.Concat(original.Inlines!.OfType<Run>().Select(run => run.Text)) == code,
                "same-length edits do not mutate a sibling or reuse stale text");
        }
        finally { window.Close(); }
        Console.WriteLine("Native code highlight: mounted fence promoted, cold evicted; focus, selection, theme and clipboard intact.");
    }
}
