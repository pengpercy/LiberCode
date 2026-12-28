using System.Diagnostics;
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
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ghostty/surface.test.ts:662. Use actual Headless platform mouse
    // input and observed routed click count, never construct a click-count
    // argument or invoke a selection resolver/handler as a substitute.
    internal static void NativeTerminalStationaryTriple()
    {
        Require(OperatingSystem.IsLinux(), "Linux Headless stationary terminal clicks");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string row = "alpha middle omega", next = "other intact row", peerText = "independent peer text";
        const string sentinel = "unchanged native clipboard";
        using var tab = new TerminalTab("same-id", "Original inert terminal", "");
        using var peer = new TerminalTab("same-id", "Independent inert terminal", "");
        var canvas = new TerminalCanvas { Session = tab };
        var other = new TerminalCanvas { Session = peer };
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,*"), Children = { canvas, other } };
        Grid.SetRow(other, 1);
        var window = new Window { Width = 850, Height = 520, Content = grid };
        var presses = new List<(int Count, Point Position, ulong Timestamp, long Observed)>();
        canvas.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            Require(ReferenceEquals(e.Source, canvas) && e.Pointer.Type == PointerType.Mouse &&
                e.KeyModifiers == KeyModifiers.None && e.GetCurrentPoint(canvas).Properties.IsLeftButtonPressed,
                "actual native routed unmodified mouse press belongs to original canvas");
            presses.Add((e.ClickCount, e.GetPosition(canvas), e.Timestamp, Stopwatch.GetTimestamp()));
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.Show(); window.Activate();
        try
        {
            Pump(150);
            tab.ScreenBuffer.FeedText(row + "\r\n" + next);
            peer.ScreenBuffer.FeedText(peerText);
            Pump(75);
            var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
            var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
            Require(width > 4 && height > 4 && Inert(tab) && Inert(peer) &&
                ReferenceEquals(canvas.Session, tab) && ReferenceEquals(other.Session, peer) &&
                canvas.IsEffectivelyVisible && other.IsEffectivelyVisible && window.IsActive &&
                ReadRow(tab, 0) == row && ReadRow(tab, 1) == next && ReadRow(peer, 0) == peerText &&
                tab.ScreenBuffer.GetSnapshot(0).RowWraps.Count == 0,
                "actual original unwrapped visible rows and independently mounted inert peer");
            var center = new Point(Math.Round(14 + (8 + .5) * width), Math.Round(10 + .5 * height));
            // Same relative 2/-1, 1/+1 displacement as frozen events
            // (20,30),(22,29),(21,31), safely inside one painted word cell.
            var samples = new[] { center, center + new Vector(2, -1), center + new Vector(1, 1) };
            Require(samples.All(p => (int)((p.X - 14) / width) == 8 && (int)((p.Y - 10) / height) == 0),
                "all three exact shifted offsets are inside the same original word cell");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native clipboard");
            var startSelection = typeof(TerminalCanvas).GetField("_selStart", hidden)!;
            var endSelection = typeof(TerminalCanvas).GetField("_selEnd", hidden)!;
            bool PeerUntouched() => ReferenceEquals(other.Session, peer) && !other.IsFocused &&
                startSelection.GetValue(other) is null && endSelection.GetValue(other) is null &&
                ReadRow(peer, 0) == peerText && Inert(peer);
            bool OriginalOwner() => ReferenceEquals(canvas.Session, tab) && canvas.IsFocused && window.IsActive &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas) && ReadRow(tab, 0) == row &&
                ReadRow(tab, 1) == next && PeerUntouched() && Inert(tab);

            Sequence(1);
            Require(OriginalOwner() && Copy() == sentinel, "actual stationary first click never creates a copy range");
            Sequence(2);
            Require(OriginalOwner() && Copy() == "middle", "actual shifted stationary double click selects and copies exactly the complete word");
            Console.WriteLine("Native terminal stationary triple preflight: actual shifted single and double mouse counts, exact inert word clipboard, peer untouched.");
            Sequence(3);
            Require(OriginalOwner() && Copy() == row, "actual 1/2/3 stationary mouse sequence copies the complete visible row, not the word or next row");
            Console.WriteLine("Native terminal stationary triple vector: actual routed click counts 1/2/3 at frozen relative offsets and about 200 ms, complete line clipboard.");
            // Verify the same-ID other canvas never acquired the original
            // completed range, even when physically focused afterwards.
            var peerPoint = other.TranslatePoint(new Point(25, 22), window) ??
                throw new InvalidOperationException("Peer not mounted");
            Require(ReferenceEquals(window.InputHitTest(peerPoint), other), "actual distinct peer owns its own physical point");
            Pump(750);
            window.MouseMove(peerPoint);
            window.MouseDown(peerPoint, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(peerPoint, MouseButton.Left, RawInputModifiers.None);
            Require(other.IsFocused && !canvas.IsFocused && ReadRow(peer, 0) == peerText &&
                ReadRow(tab, 0) == row && startSelection.GetValue(other) is null && endSelection.GetValue(other) is null &&
                Copy() == sentinel && Inert(tab) && Inert(peer), "physical peer focus/copy never inherits the original triple-click range");
            Console.WriteLine("Native terminal stationary triple accepted: actual Headless 1/2/3 offset clicks, exact word/line copy, separate peer never inherits selection.");

            void Sequence(int count)
            {
                Pump(750);
                presses.Clear();
                for (var i = 0; i < count; i++)
                {
                    var local = samples[i];
                    var point = canvas.TranslatePoint(local, window) ??
                        throw new InvalidOperationException("Original canvas not mounted");
                    Require(ReferenceEquals(window.InputHitTest(point), canvas), "actual shifted mouse point hits original exact canvas");
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                    window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                    if (i + 1 < count) Pump(200);
                }
                Pump(65);
                Require(presses.Select(press => press.Count).SequenceEqual(Enumerable.Range(1, count)),
                    $"actual routed click sequence is precisely 1..{count}");
                for (var i = 0; i < count; i++)
                {
                    var observed = presses[i];
                    Require(Math.Abs(observed.Position.X - samples[i].X) < .25 &&
                        Math.Abs(observed.Position.Y - samples[i].Y) < .25,
                        "actual routed press has the exact requested small displacement");
                    if (i == 0) continue;
                    var delay = Stopwatch.GetElapsedTime(presses[i - 1].Observed, observed.Observed).TotalMilliseconds;
                    Require(delay is >= 180 and <= 350 && observed.Timestamp >= presses[i - 1].Timestamp,
                        $"actual Headless routed events about 200 ms apart (observed {delay:F1} ms), nondecreasing native timestamps");
                }
                Require(OriginalOwner(), "actual sequence retained exact original canvas focus, unchanged source and peer");
            }
            string? Copy()
            {
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel, "fresh actual native clipboard sentinel");
                var modifiers = RawInputModifiers.Control | RawInputModifiers.Shift;
                window.KeyPress(Key.C, modifiers, PhysicalKey.C, null);
                window.KeyRelease(Key.C, modifiers, PhysicalKey.C, null);
                Pump(70);
                return clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            }
        }
        finally { window.Close(); }

        static string ReadRow(TerminalTab owner, int index) =>
            new string(owner.ScreenBuffer.GetSnapshot(0).Lines[index].Select(cell => cell.Char).ToArray()).TrimEnd();
        static bool Inert(TerminalTab owner) => owner.WorkingDirectory is null && owner.RemoteHost is null &&
            typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(owner) is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(owner) is null;
    }
}
