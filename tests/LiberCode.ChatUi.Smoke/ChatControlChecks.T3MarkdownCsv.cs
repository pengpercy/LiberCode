using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3MarkdownTableCsv()
    {
        var markdown = new MarkdownBody
        {
            SourceText = """
                | Col A | Col B |
                | --- | --- |
                | line 1 line 2 | para 1 para 2 |
                | visible | a, "b" |
                """
        };
        var window = new Window { Width = 640, Height = 380, Content = markdown };
        window.Show();
        try
        {
            Pump(180);
            var cells = markdown.GetVisualDescendants().OfType<FindTextBlock>().ToArray();
            Require(cells.Length == 6, "real MarkdownBody renders a native two-column table");
            var select = typeof(MarkdownBody).GetMethod("SelectAllBlocks", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var selectedText = typeof(MarkdownBody).GetMethod("CopyBlockSelection", BindingFlags.Instance | BindingFlags.NonPublic)!;
            select.Invoke(markdown, null);
            Require(selectedText.Invoke(markdown, null) is string tsv &&
                    tsv == "Col A\tCol B\nline 1 line 2\tpara 1 para 2\nvisible\ta, \"b\"",
                "default selection still uses the original TSV");

            // Install synthetic visual inlines in the existing table cells to exercise the
            // same line/block separators and hidden label as the T3 DOM fixture without HTML.
            cells[2].Inlines!.Clear();
            cells[2].Inlines!.Add(new Run("line 1"));
            cells[2].Inlines!.Add(new LineBreak());
            cells[2].Inlines!.Add(new Run("line 2"));
            cells[3].Inlines!.Clear();
            cells[3].Inlines!.Add(new Run("para 1\r\npara 2"));
            cells[4].Inlines!.Insert(0, new InlineUIContainer(new TextBlock { Text = "hidden", IsVisible = false }));
            Pump(120);

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            clipboard.SetTextAsync("untouched").GetAwaiter().GetResult();
            var position = Center(cells[0], window);
            window.MouseMove(position);
            window.MouseDown(position, MouseButton.Right);
            window.MouseUp(position, MouseButton.Right);
            Pump(150);
            var menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single();
            var copy = menu.Items.OfType<MenuItem>().Single(item => item.Name == "MarkdownCopyTableCsv");
            Require(menu.IsOpen && copy.IsEnabled &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "untouched",
                "right click exposes the dedicated item and does not copy before the action");
            copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(150);
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() ==
                    "Col A,Col B\nline 1 line 2,para 1 para 2\nvisible,\"a, \"\"b\"\"\"",
                "native CSV menu copies visible cells with escaped quotes, no hidden inline, and normalized line breaks");
        }
        finally { window.Close(); }
        Console.WriteLine("Markdown table CSV: native context menu, literal clipboard, unchanged TSV.");
    }
}
