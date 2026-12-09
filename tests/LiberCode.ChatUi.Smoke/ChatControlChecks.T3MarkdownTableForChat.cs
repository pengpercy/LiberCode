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
    internal static void T3MarkdownTableForChat()
    {
        var markdown = new MarkdownBody
        {
            SourceText = """
                | Name | Amount |
                | --- | ---: |
                | Ada | 1,200 |
                | 東京 | 5 |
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
            var copy = menu.Items.OfType<MenuItem>().Single(item => item.Name == "MarkdownCopyTableForChat");
            Require(menu.IsOpen && copy.IsEnabled &&
                    menu.Items.OfType<MenuItem>().Any(item => item.Name == "MarkdownCopyTableCsv") &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "untouched",
                "new table action coexists with CSV and cannot copy on opening the native menu");
            copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(150);
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() ==
                    "```\nName  Amount\n----  ------\nAda    1,200\n東京       5\n```",
                "native menu copies a plain monospaced table with Markdown-column alignment");
        }
        finally { window.Close(); }
        Console.WriteLine("Markdown table chat copy: native context menu, CJK width, right alignment, fenced text.");
    }
}
