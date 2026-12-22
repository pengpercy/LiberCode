using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTerminalPrintedPathCopy()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string prefix = @"PS C:\repo\dir 1";
        const string suffix = @"\test> ";
        const string literal = @"C:\repo\dir 1\test";
        const string drive = @"C:\repo\file.ts";
        const string home = "~/project/file";
        const string clear = "\u001b[2J\u001b[H";
        const string lead = "literal terminal output\r\nright mouse is not a terminal command\r\n";
        const string sentinel = "terminal printed path: clipboard unchanged";
        const string fresh = "terminal printed path: fresh clipboard after redraw";
        using var tab = new TerminalTab("printed-path", "Inert terminal path fixture", "");
        var canvas = new TerminalCanvas { Session = tab };
        var window = new Window { Width = 745, Height = 350, Content = canvas };
        var browser = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, browser.Add);
        window.Show();
        window.Activate();
        try
        {
            Pump(120);
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native clipboard.");
            var initial = tab.ScreenBuffer.GetSnapshot(0);
            Require(initial.Columns > prefix.Length + 8 && initial.Rows > 6 &&
                ReferenceEquals(canvas.Session, tab) && tab.WorkingDirectory is null &&
                typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab) is null,
                "mounted terminal has room for the exact fixture and no active terminal process");
            var pad = new string(' ', initial.Columns - prefix.Length);
            var firstCol = pad.Length + 13; // Frozen PowerShell hit in row 4, translated to the actual terminal width.
            const int secondCol = 2;
            Render(false);
            var frame = tab.ScreenBuffer.GetSnapshot(0);
            Require(frame.Columns == initial.Columns &&
                Row(frame, 2, frame.Columns) == pad + prefix && Row(frame, 3, suffix.Length) == suffix &&
                Row(frame, 4, drive.Length) == drive && Row(frame, 5, home.Length) == home &&
                frame.RowWraps[2].WrapsToNextAfterColumn == initial.Columns && frame.RowWraps[3].IsContinuation &&
                !frame.RowWraps[3].WrapsToNextAfterColumn.HasValue &&
                ReferenceEquals(window.InputHitTest(Cell(2, firstCol)), canvas) &&
                ReferenceEquals(window.InputHitTest(Cell(3, secondCol)), canvas),
                "real VT rendered the two exact PowerShell slices with reciprocal soft-wrap provenance and real hit targets");

            Write(sentinel);
            var firstMenu = OpenMenu(2, firstCol);
            Require(firstMenu.Items.OfType<MenuItem>().Any(item => item.Header is string caption &&
                caption is "将选中的终端输出引用到草稿" or "Reference selected terminal output in draft"),
                "the existing mounted context menu contains a real terminal action before testing printed paths");
            Require(Read() == sentinel && browser.Count == 0,
                "opening the actual context menu does not write clipboard or launch anything");
            Console.WriteLine("Native printed path copy preflight: actual mounted right-click opened the terminal context menu on the first exact PowerShell soft-wrap segment; the clipboard sentinel is unchanged.");
            var firstAction = CopyPathAction(firstMenu);
            Require(firstAction is { IsEnabled: true, IsVisible: true },
                "Native printed path copy semantic gap: the actual terminal context menu must offer Copy printed path on the first PowerShell soft-wrap segment.");
            Activate(firstMenu, firstAction!);
            Require(Read() == literal,
                "copy of the first physical half writes the full exact path, including backslashes and the space");

            CopyAt(3, secondCol, literal);
            CopyAt(4, 4, drive);
            CopyAt(5, 2, home);
            NoCopyAt(3, 5, "the printed PowerShell prompt's closing > is outside the path");
            NoCopyAt(3, 6, "the padding after the prompt is outside the path");
            NoCopyAt(2, pad.Length + 1, "the PowerShell PS prefix is outside the path");

            var staleMenu = OpenMenu(3, secondCol);
            var staleAction = CopyPathAction(staleMenu);
            Require(staleAction is { IsEnabled: true, IsVisible: true },
                "the still-current continuation offered the literal action before its row changed");
            Render(false, @"\else> ");
            var changed = tab.ScreenBuffer.GetSnapshot(0);
            Require(Row(changed, 3, suffix.Length) == @"\else> " && changed.RowWraps[3].IsContinuation &&
                ReferenceEquals(canvas.Session, tab),
                "real VT replaced the selected printed text under the same terminal and pointer");
            Write(fresh);
            Require(Read() == fresh, "the fresh clipboard sentinel really exists before invoking the stale action");
            Activate(staleMenu, staleAction!);
            Require(Read() == fresh, "a retired popup cannot copy either the old matched path or its new replacement");

            Render(true);
            var hard = tab.ScreenBuffer.GetSnapshot(0);
            Require(Row(hard, 2, hard.Columns) == pad + prefix && Row(hard, 3, suffix.Length) == suffix &&
                !TerminalLogicalLink.IsSoftWrapped(hard, 2) && !TerminalLogicalLink.IsSoftWrapped(hard, 3),
                "the same visible glyphs are now separated by real CRLF, with no wrap provenance");
            NoCopyAt(3, secondCol, "a hard-break continuation is not joined into a printed drive path");
            Require(tab.WorkingDirectory is null &&
                typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab) is null && browser.Count == 0,
                "only exact literal text was copied; no file/navigation, shell, browser or input occurred");
            Console.WriteLine("Native printed path copy accepted: both PowerShell halves, literal drive and home paths, exact excluded delimiters and stale popup clipboard protection.");

            void Render(bool hardBreak, string tail = suffix)
            {
                tab.ScreenBuffer.FeedText(clear + lead + pad + prefix + (hardBreak ? "\r\n" : "") + tail +
                    "\r\n" + drive + "\r\n" + home);
                Pump(95);
            }

            ContextMenu OpenMenu(int row, int col)
            {
                var point = Cell(row, col);
                Require(ReferenceEquals(window.InputHitTest(point), canvas), "the right-button pointer reaches the actual terminal cell");
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                Pump(120);
                var menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().SingleOrDefault(item => item.IsOpen);
                if (!ReferenceEquals(menu, canvas.ContextMenu) || menu is null)
                    throw new InvalidOperationException("The actual terminal context menu did not open.");
                return menu;
            }

            static MenuItem? CopyPathAction(ContextMenu menu) => menu.Items.OfType<MenuItem>()
                .SingleOrDefault(item => item.Name == "TerminalCopyPrintedPath");

            void Activate(ContextMenu menu, MenuItem action)
            {
                // The popup itself was mounted by a physical right-click.
                // Deliver its actual routed menu command, as in the PNG copy witness.
                action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (menu.IsOpen) menu.Close();
                Pump(100);
            }

            void CopyAt(int row, int col, string text)
            {
                Write(sentinel);
                var menu = OpenMenu(row, col);
                var action = CopyPathAction(menu);
                Require(action is { IsEnabled: true, IsVisible: true } && Read() == sentinel,
                    "the named action is available at the exact physical hit and merely opening it does not copy");
                Activate(menu, action!);
                Require(Read() == text, "the production action copies the exact raw path");
            }

            void NoCopyAt(int row, int col, string description)
            {
                Write(sentinel);
                var menu = OpenMenu(row, col);
                Require(CopyPathAction(menu) is not { IsEnabled: true, IsVisible: true } && Read() == sentinel, description);
                menu.Close();
                Pump(70);
            }

            Point Cell(int row, int col)
            {
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                var local = new Point(14 + (col + 0.5) * width, 10 + (row + 0.5) * height);
                return canvas.TranslatePoint(local, window) ?? throw new InvalidOperationException("Detached terminal.");
            }

            static string Row(TerminalRenderSnapshot snap, int row, int length) =>
                new(snap.Lines[row].Take(length).Select(cell => cell.Char).ToArray());

            void Write(string text)
            {
                var write = clipboard.SetTextAsync(text);
                WaitFor(() => write.IsCompletedSuccessfully, "the actual headless system clipboard write completed");
                write.GetAwaiter().GetResult();
            }
            string? Read()
            {
                var read = clipboard.TryGetTextAsync();
                WaitFor(() => read.IsCompletedSuccessfully, "the actual headless system clipboard read completed");
                return read.GetAwaiter().GetResult();
            }
        }
        finally { window.Close(); }
    }
}
