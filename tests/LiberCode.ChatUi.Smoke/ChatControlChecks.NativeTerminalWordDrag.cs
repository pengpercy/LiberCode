using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen Ghostty surface.ts preserves its word selection mode while
    // dragging; this native subset covers ordinary unwrapped ASCII rows.
    internal static void NativeTerminalWordDrag()
    {
        Require(OperatingSystem.IsLinux(), "Linux native terminal word drag");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string firstRow = "alpha middle omega", secondRow = "delta tail";
        const string raw = "pha middle ome", sentinel = "untouched clipboard";
        using var tab = new TerminalTab("word-drag", "Inert word selection", "");
        using var peer = new TerminalTab("word-drag-peer", "Inert peer", "");
        var canvas = new TerminalCanvas { Session = tab };
        var window = new Window { Width = 780, Height = 370, Content = canvas };
        var counts = new List<int>();
        canvas.AddHandler(InputElement.PointerPressedEvent, (_, e) => counts.Add(e.ClickCount),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        window.Show(); window.Activate();
        try
        {
            Pump(140);
            tab.ScreenBuffer.FeedText(firstRow + "\r\n" + secondRow);
            peer.ScreenBuffer.FeedText("bravo charlie delta");
            Pump(80);
            Require(Owns(tab) && Row(tab, 0) == firstRow && Row(tab, 1) == secondRow &&
                tab.ScreenBuffer.GetSnapshot(0).RowWraps.Count == 0 &&
                tab.WorkingDirectory is null && peer.WorkingDirectory is null,
                "actual mounted inert terminal owns two ordinary unwrapped ASCII rows");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native clipboard.");

            Begin(0, 2, clicks: 1);
            MoveRelease(0, 15);
            Require(counts.SequenceEqual([1]) && canvas.IsFocused && Copy() == raw,
                "ordinary native single-cell drag and copy produces its exact raw cell range");
            Begin(0, 2, clicks: 2);
            Release(0, 2);
            Require(counts.SequenceEqual([1, 2]) && Copy() == "alpha",
                "actual native double click without motion still copies the complete original word");
            Begin(0, 2, clicks: 2);
            Move(0, 5); // The physical pointer crosses a word separator.
            Move(0, 8);
            Move(0, 12); // A second separator must not retire word mode.
            MoveRelease(0, 15);
            Require(counts.SequenceEqual([1, 2]) && canvas.IsFocused && Owns(tab) && Row(tab, 0) == firstRow,
                "actual second click owns the same visible original row through its real pointer drag");
            var forward = Copy();
            Console.WriteLine("native terminal word drag preflight: actual single drag copied raw cells; stationary double click copied alpha; actual double-click drag reaches the interior of omega");
            if (forward == raw)
                throw new InvalidOperationException("native terminal word drag red: actual double-click drag collapses word mode to raw cell range");
            Require(forward == firstRow, "double-click drag selects complete origin and endpoint words");

            Begin(0, 15, clicks: 2); MoveRelease(0, 2);
            Require(counts.SequenceEqual([1, 2]) && Copy() == firstRow,
                "reverse double-click drag preserves both full endpoint words");
            Begin(0, 2, clicks: 2); MoveRelease(0, 3);
            Require(counts.SequenceEqual([1, 2]) && Copy() == "alpha",
                "moving within the original word preserves the entire word");
            Begin(0, 2, clicks: 2); MoveRelease(1, 2);
            Require(counts.SequenceEqual([1, 2]) && Copy() == firstRow + "\ndelta",
                "ordinary unwrapped cross-row word drag preserves both full words");
            Begin(1, 2, clicks: 2); MoveRelease(0, 15);
            Require(counts.SequenceEqual([1, 2]) && Copy() == "omega\ndelta",
                "reverse cross-row word drag preserves both full words");

            // A completed word gesture must not start copying new endpoint
            // text after release; keep the verified release snapshot as the
            // expected text for the existing copy/paint redraw guard.
            Begin(0, 2, clicks: 2); MoveRelease(1, 2);
            tab.ScreenBuffer.FeedText("\u001b[2;1H\u001b[2Kother tail");
            Pump(65);
            Require(Row(tab, 1) == "other tail" && Copy() == sentinel,
                "changed completed endpoint cannot replace the release snapshot's selected text");
            tab.ScreenBuffer.FeedText("\u001b[2;1H\u001b[2K" + secondRow);
            Pump(65);

            // A redraw of the exact endpoint while the physical pointer is
            // held retires the narrow span receipt instead of copying new text.
            Begin(0, 2, clicks: 2); Move(1, 2);
            tab.ScreenBuffer.FeedText("\u001b[2;1H\u001b[2Kother tail");
            Pump(65);
            Require(Row(tab, 1) == "other tail", "real VT endpoint row changed before release");
            Release(1, 2);
            Require(Copy() == sentinel && Owns(tab), "changed held endpoint cannot copy replacement text");
            tab.ScreenBuffer.FeedText("\u001b[2;1H\u001b[2K" + secondRow);
            Pump(65);
            Require(Row(tab, 1) == secondRow, "original second row restored for peer test");

            // A retired held word gesture cannot transfer its range to a peer.
            Begin(0, 2, clicks: 2);
            Move(0, 15);
            Require(counts.SequenceEqual([1, 2]), "actual held word drag before owner retirement");
            canvas.Session = peer;
            Pump(65);
            MoveRelease(0, 15);
            Require(Owns(peer) && Row(peer, 0) == "bravo charlie delta" && Copy() == sentinel,
                "late move/release after real session rebind cannot copy a selection into the peer");
            Begin(0, 2, clicks: 2); MoveRelease(0, 15);
            Require(counts.SequenceEqual([1, 2]) && Copy() == "bravo charlie delta" &&
                Row(tab, 0) == firstRow && Row(tab, 1) == secondRow,
                "fresh actual word drag belongs to the peer and leaves original terminal text unchanged");

            Begin(0, 2, clicks: 1); MoveRelease(0, 7);
            Require(counts.SequenceEqual([1]) && Copy() == "avo ch",
                "fresh ordinary single drag does not inherit earlier word mode");
            Console.WriteLine("native terminal word drag accepted: exact full words in forward reverse same-word cross-row physical drags, single drag and retired peer unchanged");

            bool Owns(TerminalTab expected) => ReferenceEquals(canvas.Session, expected) && canvas.IsEffectivelyVisible &&
                window.IsActive && TopLevel.GetTopLevel(canvas) == window;
            static string Row(TerminalTab owner, int row) => new string(owner.ScreenBuffer.GetSnapshot(0).Lines[row].Select(cell => cell.Char).ToArray()).TrimEnd();
            Point Cell(int row, int col)
            {
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                var point = canvas.TranslatePoint(new Point(14 + (col + .5) * width, 10 + (row + .5) * height), window)!.Value;
                Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, canvas) || canvas.IsVisualAncestorOf(hit)),
                    "actual terminal pointer target contains the requested physical cell");
                return point;
            }
            void Begin(int row, int col, int clicks)
            {
                Pump(750); // Isolate independent gestures from the OS click counter.
                counts.Clear();
                var point = Cell(row, col);
                window.MouseMove(point);
                for (var i = 0; i < clicks; i++)
                {
                    window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                    if (i + 1 < clicks) window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                }
                Require(counts.SequenceEqual(Enumerable.Range(1, clicks)) && canvas.IsFocused,
                    "actual platform click count and focused terminal owner");
            }
            void Move(int row, int col) => window.MouseMove(Cell(row, col), RawInputModifiers.LeftMouseButton);
            void Release(int row, int col)
            {
                window.MouseUp(Cell(row, col), MouseButton.Left, RawInputModifiers.None);
                Pump(55);
            }
            void MoveRelease(int row, int col) { Move(row, col); Release(row, col); }
            string? Copy()
            {
                var write = clipboard.SetTextAsync(sentinel);
                WaitFor(() => write.IsCompletedSuccessfully, "actual clipboard sentinel installed");
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel, "fresh native clipboard sentinel");
                var modifier = RawInputModifiers.Control | RawInputModifiers.Shift;
                window.KeyPress(Key.C, modifier, PhysicalKey.C, null);
                window.KeyRelease(Key.C, modifier, PhysicalKey.C, null);
                Pump(70);
                return clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            }
        }
        finally { window.Close(); }
    }
}
