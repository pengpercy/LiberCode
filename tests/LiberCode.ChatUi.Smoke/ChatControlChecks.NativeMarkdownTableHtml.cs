using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeMarkdownTableHtml()
    {
        CheckWholeMarkdownTableHtml();
        NativeMarkdownTableCellCopy();
    }

    private static void CheckWholeMarkdownTableHtml()
    {
        var markdown = new MarkdownBody
        {
            SourceText = """
                | Name | Code | Amount |
                | --- | :---: | ---: |
                | A & B | [label](https://invalid.example/private-url) | 1,200 |
                """
        };
        var window = new Window { Width = 640, Height = 380, Content = markdown };
        window.Show();
        try
        {
            Pump(180);
            var cell = markdown.GetVisualDescendants().OfType<FindTextBlock>().First();
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            clipboard.SetTextAsync("untouched").GetAwaiter().GetResult();
            var position = Center(cell, window);
            window.MouseMove(position);
            window.MouseDown(position, MouseButton.Right);
            window.MouseUp(position, MouseButton.Right);
            Pump(150);
            var menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single();
            Require(menu.IsOpen && menu.Items.OfType<MenuItem>().Any(item => item.Name == "MarkdownCopyTableCsv") &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "untouched",
                "opening the actual rendered table menu never changes the clipboard");
            var copy = menu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "MarkdownCopyTableHtml");
            Require(copy is { IsEnabled: true }, "the real native table menu has a separate HTML copy action");
            copy!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(150);
            var htmlFormat = DataFormat.CreateStringPlatformFormat(OperatingSystem.IsMacOS() ? "public.html" :
                OperatingSystem.IsWindows() ? "HTML Format" : "text/html");
            var html = clipboard.TryGetValueAsync(htmlFormat).GetAwaiter().GetResult();
            Require(html is not null && html.Contains("<table dir=\"ltr\">", StringComparison.Ordinal) &&
                html.Contains("<th align=\"center\">Code</th>", StringComparison.Ordinal) &&
                html.Contains("<td align=\"left\">A &amp; B</td>", StringComparison.Ordinal) &&
                html.Contains("<td align=\"center\">label</td>", StringComparison.Ordinal) &&
                html.Contains("<td align=\"right\">1,200</td>", StringComparison.Ordinal) &&
                !html.Contains("private-url", StringComparison.Ordinal) && !html.Contains("<a ", StringComparison.Ordinal),
                "the native clipboard exposes escaped aligned HTML with visible text only");
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "Name\tCode\tAmount\nA & B\tlabel\t1,200",
                "one transfer also includes interoperable plain text without copying a link destination");
            Console.WriteLine("Native Markdown table HTML clipboard: explicit action, aligned escaped cells and plain fallback.");
        }
        finally { window.Close(); }
    }
}
