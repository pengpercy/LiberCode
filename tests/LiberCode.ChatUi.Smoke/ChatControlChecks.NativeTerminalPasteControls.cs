using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTerminalPasteControls(bool shiftInsert = false, bool mixedUtf8 = false)
    {
        if (shiftInsert && !OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string open = "\u001b[200~", close = "\u001b[201~";
        using var tab = new TerminalTab("clipboard", "In-memory paste", "");
        using var sink = new PasteFrameRecorder();
        // Only the descriptor and an injected in-memory transport; no process or connection.
        var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
            "offline-fixture", "/fixture", registered: true)!;
        var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
            [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
        using var session = (InteractivePtySession)ctor.Invoke([tab.Id, plan, sink, Array.Empty<byte>(), tab.ScreenBuffer]);
        typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));
        var canvas = new TerminalCanvas { Session = tab };
        var window = new Window { Width = 660, Height = 280, Content = canvas };
        window.Show();
        try
        {
            Pump(120);
            Require(canvas.Focus() && !tab.ScreenBuffer.BracketedPasteMode, "the plain canvas is focused");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            var attachment = typeof(TerminalCanvas).GetField("_inputAttachment", hidden)!.GetValue(canvas)!;
            var tail = attachment.GetType().GetField("_tail", hidden)!;
            if (mixedUtf8)
            {
                // The emoji begins at byte 65535, immediately before a nominal 64 KiB
                // cut. Each actual frame must be independently valid UTF-8.
                var mixedPrefix = new string('p', 65_535);
                var unicodeTail = "🙂" + new string('界', 11_538) + new string('x', 22_924);
                var text = mixedPrefix + unicodeTail + "\n";
                var normalized = mixedPrefix + unicodeTail + "\r";
                var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
                Require(text.Length == 100_000 && strict.GetByteCount(normalized) == 123_078,
                    "the mixed clipboard has the exact UTF-16 and normalized UTF-8 lengths");
                var frames = Paste(text, 2);
                Require(frames.Length == 2 && frames[0].Length == 65_535 && frames[1].Length == 57_543 &&
                    strict.GetString(frames[0]) == mixedPrefix && strict.GetString(frames[1]) == unicodeTail + "\r" &&
                    frames.SelectMany(frame => frame).SequenceEqual(strict.GetBytes(normalized)),
                    "plain paste retains entire UTF-8 scalars across the nominal 64 KiB boundary");
                tab.ScreenBuffer.FeedText("\u001b[?2004h");
                Require(tab.ScreenBuffer.BracketedPasteMode, "the same focused canvas now enables bracketed paste");
                frames = Paste(text, 4);
                Require(frames.Length == 4 && frames[1].Length == 65_535 && frames[2].Length == 57_543 &&
                    strict.GetString(frames[0]) == open && strict.GetString(frames[1]) == mixedPrefix &&
                    strict.GetString(frames[2]) == unicodeTail + "\r" && strict.GetString(frames[3]) == close &&
                    frames.SelectMany(frame => frame).SequenceEqual(strict.GetBytes(open + normalized + close)),
                    "the exact UTF-8 payload frames are surrounded by one opener and one closer");
                window.KeyTextInput("z");
                WaitFor(() => sink.Frames.Count > 0, "ordinary typing reaches the same inert terminal after the clipboard");
                Require(Exact(sink.Frames.ToArray(), "z") && !tab.HasInputFeedback &&
                    canvas.IsFocused && ReferenceEquals(canvas.Session, tab),
                    "ordinary typing follows the balanced paste without replay or warning");
                Console.WriteLine("native mixed UTF-8 clipboard: 100000 UTF-16 units, 123078 bytes, scalar-safe 65535/57543 frames; ordinary z");
                return;
            }
            if (shiftInsert)
            {
                const string text = "offline clipboard label";
                Require(Exact(Paste(text, 1), text), "the existing physical paste reaches only the inert recorder");
                clipboard.SetTextAsync(text).GetAwaiter().GetResult();
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == text && canvas.IsFocused,
                    "the owned focused terminal has the exact synthetic clipboard input");

                Insert(RawInputModifiers.Shift);
                WaitFor(() => sink.Frames.Count > 0,
                    "native terminal Shift+Insert paste red: exact physical Shift+Insert reaches the inert recorder");
                Require(Exact(sink.Frames.ToArray(), text), "exact Shift+Insert sends one plain paste frame");
                sink.Frames.Clear();

                Insert(RawInputModifiers.None);
                WaitFor(() => sink.Frames.Count > 0, "plain Insert reaches its exact local terminal frame");
                Require(Exact(sink.Frames.ToArray(), "\u001b[2~"),
                    "plain Insert sends only the standard terminal frame, not the clipboard text");
                sink.Frames.Clear();
                Insert(RawInputModifiers.Control);
                Insert(RawInputModifiers.Shift | RawInputModifiers.Alt);
                Pump(120);
                Require(sink.Frames.IsEmpty, "empty-selection Ctrl+Insert and extra-modified Shift+Insert never paste");

                Insert(RawInputModifiers.Control | RawInputModifiers.Alt);
                WaitFor(() => sink.Frames.Count > 0, "Ctrl+Alt+Insert still reaches the existing terminal input route");
                Require(Exact(sink.Frames.ToArray(), "\u001b[2;7~"), "Ctrl+Alt+Insert preserves its exact modified CSI");
                Console.WriteLine("native terminal Shift+Insert regression accepted: clipboard paste, plain Insert frame, empty copy and extra-modifier guards, exact modified CSI");
                return;

                void Insert(RawInputModifiers modifiers)
                {
                    window.KeyPress(Key.Insert, modifiers, PhysicalKey.Insert, null);
                    window.KeyRelease(Key.Insert, modifiers, PhysicalKey.Insert, null);
                }
            }
            // terminalInput.test.ts:54-56, with only inert labels surrounding the delimiter.
            var plain = Paste("alpha" + close + "beta\n", 1);
            Console.WriteLine($"Terminal paste plain: frames={plain.Length}, escapes={plain.Single().Count(b => b == 27)}");
            Require(Exact(plain, "alpha [201~beta\r"),
                "clipboard controls must become spaces before ordinary terminal input");

            var c0 = new string(Enumerable.Range(0, 32).Select(i => (char)i).ToArray());
            var expected = new string(' ', 9) + "\t\r  \r" + new string(' ', 19);
            var controls = Paste(c0 + "\u007f漢字🙂\r\nA\nB\rC\t", 1);
            Require(Exact(controls, expected + "漢字🙂\rA\rB\rC\t"),
                "each denied C0 and DEL is one space, preserving tabs, CR, Unicode and normalized line breaks");
            // Exact frozen terminalInput.test.ts:50. Use actual clipboard and
            // mounted canvas, not a duplicated newline replacement formula.
            const string frozenNewlines = "one\ntwo\r\nthree\n";
            const string frozenNormalized = "one\rtwo\rthree\r";
            Require(Exact(Paste(frozenNewlines, 1), frozenNormalized) &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == frozenNewlines &&
                !tab.ScreenBuffer.BracketedPasteMode && canvas.IsFocused && ReferenceEquals(canvas.Session, tab),
                "frozen LF and CRLF each produce exactly one CR without rewriting actual clipboard or owner");

            var prefix = new string('p', 65_535);
            var large = prefix + close + "tail\t🙂\n";
            Require(Exact(Paste(large, 2), prefix + " ", "[201~tail\t🙂\r"),
                "large plain paste is filtered before the 64 KiB boundary");
            tab.ScreenBuffer.FeedText("\u001b[?2004h");
            Require(tab.ScreenBuffer.BracketedPasteMode, "the original canvas now uses bracketed paste");
            Require(Exact(Paste(frozenNewlines, 3), open, frozenNormalized, close) &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == frozenNewlines &&
                canvas.IsFocused && ReferenceEquals(canvas.Session, tab) && !tab.HasInputFeedback,
                "the same exact frozen normalized payload is unchanged between single owned bracket frames");
            Console.WriteLine("Native terminal paste frozen :50 accepted: exact LF/CRLF to single CR in plain and bracketed clipboard frames, source clipboard unchanged.");
            Require(Exact(Paste("A" + open + "B" + close + "C", 3), open, "A [200~B [201~C", close),
                "clipboard delimiters are text; only the transport owns framing");
            Require(Exact(Paste(large, 4), open, prefix + " ", "[201~tail\t🙂\r", close),
                "the original opening and closing frames surround all filtered chunks exactly once");
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            WaitFor(() => !sink.Frames.IsEmpty, "a keyboard interrupt still reaches the same in-memory session");
            Require(Exact(sink.Frames.ToArray(), "\u0003") && !tab.HasInputFeedback,
                "clipboard normalization does not filter control keys or create input errors");
            Console.WriteLine("Terminal paste matrix: C0 DEL Unicode CRLF plain 64KiB bracketed Ctrl+C");

            byte[][] Paste(string text, int frameCount)
            {
                Require(canvas.IsFocused && sink.Frames.IsEmpty, "the original canvas is ready for a clean paste");
                clipboard.SetTextAsync(text).GetAwaiter().GetResult();
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == text, "the headless clipboard retained the exact input");
                var previous = (Task)tail.GetValue(attachment)!;
                var keys = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control | RawInputModifiers.Shift;
                window.KeyPress(Key.V, keys, PhysicalKey.V, null);
                window.KeyRelease(Key.V, keys, PhysicalKey.V, null);
                WaitFor(() => tail.GetValue(attachment) is Task current && !ReferenceEquals(previous, current) &&
                    current.IsCompletedSuccessfully && sink.Frames.Count >= frameCount, "the real paste chord delivered its frames");
                var frames = sink.Frames.ToArray();
                sink.Frames.Clear();
                return frames;
            }
        }
        finally { window.Close(); }

        static bool Exact(byte[][] frames, params string[] expected) => frames.Length == expected.Length &&
            frames.Select((frame, index) => frame.SequenceEqual(Encoding.UTF8.GetBytes(expected[index]))).All(match => match);
    }

    private sealed class PasteFrameRecorder : ITerminalPtyTransport
    {
        private readonly TaskCompletionSource<int?> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<byte[]> Frames { get; } = new();
        public Stream Output => Stream.Null;
        public Task<int?> Completion => _exit.Task;
        public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        {
            Frames.Enqueue(bytes.ToArray());
            return ValueTask.CompletedTask;
        }
        public void Resize(int columns, int rows) { }
        public void Dispose() => _exit.TrySetResult(null);
    }
}
