using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static async Task ChatCodeFence()
    {
        var code = "const label = \"" + new string('a', 180) + "\";\n\nconsole.log(label, 42);";
        var markdown = "Before the fence\n\n```javascript\n" + code + "\n```\n\n```text\nfirst\nsecond\n```";
        var body = new MarkdownBody { EnhanceCodeFences = true, SourceText = markdown };
        var window = new Window { Width = 460, Height = 600, Content = body, RequestedThemeVariant = ThemeVariant.Light };
        window.Show();
        try
        {
            Pump(200);
            var fences = body.GetVisualDescendants().OfType<Border>().Where(x => x.Classes.Contains("chatCodeBlock")).ToArray();
            Require(fences.Length == 2, "Markdown creates one native frame per fence");
            var fence = fences[0];
            var codeBlock = fence.GetVisualDescendants().OfType<FindTextBlock>().Single();
            var gutter = fence.GetVisualDescendants().OfType<Control>().Single(x => x.Classes.Contains("chatCodeGutter"));
            var gutterCount = gutter.GetType().GetProperty("LineCount", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var top = gutter.GetType().GetMethod("LineTop", BindingFlags.Instance | BindingFlags.NonPublic)!;
            double LineTop(int id) => (double)top.Invoke(gutter, [id])!;
            Require((int)gutterCount.GetValue(gutter)! == 3 && !gutter.IsHitTestVisible,
                "numbers count source lines including blank lines and are outside the selection");
            var runs = codeBlock.Inlines!.OfType<Run>().ToArray();
            var keyword = runs.First(x => x.Text == "const");
            Require((keyword.Foreground as ISolidColorBrush)?.Color == Color.Parse("#a40e26")
                && runs.Any(run => run.Text == "42" && (run.Foreground as ISolidColorBrush)?.Color == Color.Parse("#953800"))
                && string.Concat(runs.Select(x => x.Text)) == code, "syntax highlighting keeps the exact source");
            var plain = fences[1].GetVisualDescendants().OfType<FindTextBlock>().Single();
            Require(plain.Text == "first\nsecond" &&
                (plain.Inlines?.OfType<Run>().All(run => run.Foreground is null || Equals(run.Foreground, plain.Foreground)) ?? true),
                $"plain fences stay uncolored: {plain.Text}");
            codeBlock.FindQuery = "console.log";
            var find = typeof(FindTextBlock).GetMethod("FindSpans", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Require(((ValueTuple<int, int>[])find.Invoke(codeBlock, [])!).Single().Item1 == code.IndexOf("console.log", StringComparison.Ordinal),
                "search offsets span colored runs and blank lines");

            var wrap = fence.GetVisualDescendants().OfType<ToggleButton>().Single(x => x.Classes.Contains("chatCodeWrap"));
            var copy = fence.GetVisualDescendants().OfType<Button>().Single(x => x.Classes.Contains("chatCodeCopy"));
            var scroll = fence.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Require(copy.Cursor?.ToString() == StandardCursorType.Hand.ToString() &&
                    Center(wrap, window).X < Center(copy, window).X, "hand cursor on copy, wrap immediately to its left");
            Require(wrap.IsChecked == false && scroll.Extent.Width > scroll.Viewport.Width &&
                scroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto, "the default keeps horizontal scrolling");
            var before = LineTop(2) - LineTop(0);
            Require(before is >= 35 and <= 38, $"unwrapped third source line is aligned: {before}");

            Click(window, wrap);
            Require(wrap.IsChecked == true && codeBlock.TextWrapping == TextWrapping.Wrap &&
                scroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled &&
                LineTop(2) > before + 18 && (int)gutterCount.GetValue(gutter)! == 3,
                "wrapped continuations occupy visual rows without creating extra line numbers");
            Require(!fences[1].GetVisualDescendants().OfType<ToggleButton>().Single(x => x.Classes.Contains("chatCodeWrap")).IsChecked!.Value,
                "wrap state is per code block");

            Click(window, copy);
            Require(await window.Clipboard!.TryGetTextAsync() == code, "copy ignores line numbers, colors, and visual wrapping");
            codeBlock.SelectAll();
            window.RequestedThemeVariant = ThemeVariant.Dark;
            Pump(100);
            Require((keyword.Foreground as ISolidColorBrush)?.Color == Color.Parse("#ff7b72") &&
                codeBlock.SelectedText == code, "live theme change updates ink without rewriting selection");
            Click(window, wrap);
            Require(wrap.IsChecked == false && codeBlock.TextWrapping == TextWrapping.NoWrap &&
                scroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto, "wrap is reversible");

            // Streaming rebuilds the last incomplete block; the per-fence toggle should survive that append.
            body.SourceText = "```javascript\n" + code;
            Pump(90);
            var liveWrap = body.GetVisualDescendants().OfType<ToggleButton>().Single(x => x.Classes.Contains("chatCodeWrap"));
            Click(window, liveWrap);
            body.SourceText += "\nconsole.log(label);\n```";
            Pump(90);
            Require(body.GetVisualDescendants().OfType<ToggleButton>().Single(x => x.Classes.Contains("chatCodeWrap")).IsChecked == true,
                "a streamed fence keeps its wrap setting when more code arrives");

            body.EnhanceCodeFences = false;
            Pump(90);
            Require(!body.GetVisualDescendants().OfType<Control>().Any(x =>
                x.Classes.Contains("chatCodeWrap") || x.Classes.Contains("chatCodeGutter")),
                "Markdown outside conversation surfaces retains its original code controls");
        }
        finally { window.Close(); }

        Console.WriteLine("Chat code: syntax colors, physical line numbers, hand cursor, per-fence wrapping, raw clipboard and streaming.");
    }
}
