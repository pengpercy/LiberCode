using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Threading.Channels;
using Avalonia.Controls;
using Avalonia.Styling;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTerminalBackgroundQuery()
    {
        // Frozen Ghostty core.test.ts c4dcb1058da192d0: OSC 11 asks for the
        // actual terminal background. Both input delimiters are legitimate.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var tab = new TerminalTab("terminal-background-query", "Mounted terminal query", "");
        using var transport = new BackgroundQueryPty();
        // Same session injection boundary as NativeTerminalPasteControls:
        // descriptor only, no remote connection, subprocess or shell. The
        // actual session's output pump and private response subscription run.
        var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
            "offline-fixture", "/fixture", registered: true)!;
        var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
            [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
        using var session = (InteractivePtySession)ctor.Invoke([tab.Id, plan, transport, Array.Empty<byte>(), tab.ScreenBuffer]);
        typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));

        var canvas = new TerminalCanvas { Session = tab };
        var window = new Window { Width = 660, Height = 280, Content = canvas };
        window.Show();
        try
        {
            Pump(120);
            Require(canvas.IsEffectivelyVisible && canvas.Bounds.Height > 0 && ReferenceEquals(canvas.Session, tab) &&
                ReferenceEquals(session.Buffer, tab.ScreenBuffer), "a measured native terminal owns exactly the test PTY");
            var dark = canvas.ActualThemeVariant == ThemeVariant.Dark;
            var expected = dark ? "1717/1717/1919" : "fcfc/fcfc/fcfc";
            const string title = "Background fixture";
            const string screenText = "color fixture ready";
            transport.Emit("\u001b]0;" + title + "\u0007" + screenText + "\u001b[3;4H");
            WaitFor(() => tab.ScreenBuffer.Title == title &&
                tab.ScreenBuffer.GetSnapshot(0) is { CursorRow: 2, CursorCol: 3 } frame &&
                new string(frame.Lines[0].Take(screenText.Length).Select(cell => cell.Char).ToArray()) == screenText,
                "real PTY output was parsed into the mounted title, known cursor and exact text");
            var before = tab.ScreenBuffer.GetSnapshot(0);
            Require(transport.Writes.IsEmpty, "attachment and palette synchronization emit no terminal replies");
            transport.Emit("\u001b[6n");
            WaitFor(() => transport.Writes.Count == 1, "ordinary DSR traverses the actual exact session back to its PTY");
            Require(transport.Writes.TryDequeue(out var dsr) && dsr.SequenceEqual(Encoding.ASCII.GetBytes("\u001b[3;4R")),
                "the actual PTY writes precisely the established cursor-position response");
            WaitFor(() => transport.Reads >= 3, "PTY output pump is awaiting the next frame after DSR");
            Console.WriteLine("Native terminal background preflight: mounted owned PTY delivered exact ordinary DSR.");

            Probe("\u001b]11;", "?\u001b", "\\",
                "W1061 red: mounted terminal must reply to the real split OSC 11 background query.");
            Probe("\u001b]11", ";?", "\u0007", "a BEL-terminated PTY query returns the same exact color once");
            var after = tab.ScreenBuffer.GetSnapshot(0);
            Require(tab.ScreenBuffer.Title == title && before.CursorRow == after.CursorRow && before.CursorCol == after.CursorCol &&
                before.Rows == after.Rows && before.Columns == after.Columns &&
                before.Lines.SelectMany(line => line).SequenceEqual(after.Lines.SelectMany(line => line)) &&
                !tab.HasInputFeedback, "two read-only background queries leave actual title, cursor, screen and feedback unchanged");
            Console.WriteLine("Native terminal background query: exact " + (dark ? "dark" : "light") +
                " mounted color, one reply per ST/BEL query, no screen or title mutation.");

            void Probe(string first, string second, string terminator, string marker)
            {
                var reads = transport.Reads;
                transport.Emit(first);
                WaitFor(() => transport.Reads > reads, "first OSC fragment reaches the real output pump");
                reads = transport.Reads;
                transport.Emit(second);
                WaitFor(() => transport.Reads > reads, "second OSC fragment reaches the real output pump");
                Require(transport.Writes.IsEmpty, "an unfinished query writes no response");
                reads = transport.Reads;
                transport.Emit(terminator);
                WaitFor(() => transport.Reads > reads, "OSC terminator has passed through the real output pump");
                WaitFor(() => !transport.Writes.IsEmpty, marker);
                Pump(100);
                Require(transport.Writes.Count == 1 && transport.Writes.TryDequeue(out var frame) &&
                    frame.SequenceEqual(Encoding.ASCII.GetBytes("\u001b]11;rgb:" + expected + "\u001b\\")),
                    "the owning PTY receives exactly one ST reply with each actual mounted color channel expanded to four hex digits");
            }
        }
        finally { window.Close(); }
    }

    private sealed class BackgroundQueryPty : Stream, ITerminalPtyTransport
    {
        private readonly Channel<byte[]> _output = Channel.CreateUnbounded<byte[]>();
        private readonly TaskCompletionSource<int?> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _reads;
        public int Reads => Volatile.Read(ref _reads);
        public ConcurrentQueue<byte[]> Writes { get; } = new();
        public Stream Output => this;
        public Task<int?> Completion => _exit.Task;
        public void Emit(string output) =>
            Require(_output.Writer.TryWrite(Encoding.ASCII.GetBytes(output)), "owned in-memory PTY accepts a fixture output chunk");
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _reads);
            if (!await _output.Reader.WaitToReadAsync(cancellationToken) || !_output.Reader.TryRead(out var chunk)) return 0;
            chunk.AsMemory().CopyTo(buffer);
            return chunk.Length;
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Writes.Enqueue(bytes.ToArray());
            return ValueTask.CompletedTask;
        }
        public void Resize(int columns, int rows) { }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _output.Writer.TryComplete();
                _exit.TrySetResult(null);
            }
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() { }
    }
}
