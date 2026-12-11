using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCancelWritingBracketedPaste()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string start = "\x1B[200~", end = "\x1B[201~";
        const int limit = 64 * 1024;
        using var tab = new TerminalTab("writing-paste", "In-memory paste", "");
        using var sink = new HeldPasteTransport();
        var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
            "offline-fixture", "/fixture", registered: true)
            ?? throw new InvalidOperationException("the synthetic PTY descriptor requires no process");
        var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
            [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
        InteractivePtySession Wire(TerminalTab terminal, HeldPasteTransport transport)
        {
            var pty = (InteractivePtySession)ctor.Invoke(
                [terminal.Id, plan, transport, Array.Empty<byte>(), terminal.ScreenBuffer]);
            typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(terminal, Task.FromResult(pty));
            return pty;
        }
        using var session = Wire(tab, sink);
        tab.ScreenBuffer.Feed(Encoding.ASCII.GetBytes("\x1B[?2004h"));
        var canvas = new TerminalCanvas { Session = tab };
        var window = new Window { Content = canvas, Width = 640, Height = 420 };
        window.Show();
        try
        {
            Pump(80);
            Require(canvas.Focus() && tab.ScreenBuffer.BracketedPasteMode, "actual canvas is focused in DEC bracketed mode");
            Func<Task<string?>> clipboard = () => Task.FromResult<string?>(new string('p', 3 * limit));
            var pending = (Task)typeof(TerminalCanvas).GetMethod("PasteFromAsync", hidden)!.Invoke(canvas, [clipboard])!;
            for (var tick = 0; tick < 100 && !sink.FirstPayload.Task.IsCompleted; tick++) Pump(10);
            Require(sink.FirstPayload.Task.IsCompletedSuccessfully,
                "the paste already reached the held transport, not merely a clipboard wait");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            window.KeyTextInput("Z");
            Require(!sink.Committed.Contains('\x03') && !sink.Committed.Contains('Z'),
                "new input does not splice into the still-held frame");

            sink.Release.TrySetResult();
            for (var tick = 0; tick < 100 && (!sink.Committed.EndsWith('Z') || !pending.IsCompleted); tick++) Pump(15);
            var delivered = sink.Committed;
            var suffix = end + "\x03Z";
            Require(delivered.StartsWith(start, StringComparison.Ordinal) && delivered.EndsWith(suffix, StringComparison.Ordinal) &&
                    delivered.Length > start.Length + suffix.Length,
                "the old bracket closes exactly before Ctrl+C and the fresh key, and old queued Enter is gone");
            var body = delivered[start.Length..^suffix.Length];
            Require(sink.FirstPayload.Task.Result <= limit && body.Length <= limit && body.All(ch => ch == 'p'),
                "only the single bounded payload write already in progress survives cancellation");
            Require(pending.IsCompletedSuccessfully, "the cancelled paste settles without fault");

            using var oldTab = new TerminalTab("detaching-paste", "Original paste owner", "");
            using var nextTab = new TerminalTab("next-paste", "Independent replacement", "");
            using var oldSink = new HeldPasteTransport();
            using var nextSink = new HeldPasteTransport();
            using var oldPty = Wire(oldTab, oldSink);
            using var nextPty = Wire(nextTab, nextSink);
            try
            {
                oldTab.ScreenBuffer.Feed(Encoding.ASCII.GetBytes("\x1B[?2004h"));
                canvas.Session = oldTab;
                Require(canvas.Focus(), "the old attachment owns the next real paste");
                var stale = (Task)typeof(TerminalCanvas).GetMethod("PasteFromAsync", hidden)!.Invoke(canvas, [clipboard])!;
                for (var tick = 0; tick < 100 && !oldSink.FirstPayload.Task.IsCompleted; tick++) Pump(10);
                Require(oldSink.FirstPayload.Task.IsCompletedSuccessfully, "the prior physical session is waiting in a payload frame");
                canvas.Session = nextTab;
                Require(canvas.Focus(), "the replacement canvas is focused independently");
                window.KeyTextInput("N");
                for (var tick = 0; tick < 100 && nextSink.Committed != "N"; tick++) Pump(10);
                Require(nextSink.Committed == "N" && !oldSink.Release.Task.IsCompleted,
                    "new input reaches only the next session while the old transport is still held");
                oldSink.Release.TrySetResult();
                for (var tick = 0; tick < 100 && !stale.IsCompleted; tick++) Pump(10);
                var oldBytes = oldSink.Committed;
                Require(stale.IsCompletedSuccessfully && oldBytes.StartsWith(start, StringComparison.Ordinal) &&
                    oldBytes.EndsWith(end, StringComparison.Ordinal) && oldBytes.Length > start.Length + end.Length &&
                    oldBytes.Length <= start.Length + limit + end.Length && oldBytes[start.Length..^end.Length].All(c => c == 'p') &&
                    nextSink.Committed == "N",
                    "an old session may balance its own one in-flight frame but cannot reach the replacement");
            }
            finally { oldSink.Release.TrySetResult(); }
        }
        finally { sink.Release.TrySetResult(); window.Close(); }
    }

    private sealed class HeldPasteTransport : ITerminalPtyTransport
    {
        private readonly TaskCompletionSource<int?> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<byte> _committed = [];
        public Stream Output => Stream.Null;
        public Task<int?> Completion => _exit.Task;
        public TaskCompletionSource<int> FirstPayload { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Committed { get { lock (_committed) return Encoding.ASCII.GetString(_committed.ToArray()); } }
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        {
            var owned = bytes.ToArray();
            if (Array.IndexOf(owned, (byte)'p') >= 0 && FirstPayload.TrySetResult(owned.Length))
                await Release.Task.ConfigureAwait(false);
            lock (_committed) _committed.AddRange(owned);
        }
        public void Resize(int columns, int rows) { }
        public void Dispose() { Release.TrySetResult(); _exit.TrySetResult(null); }
    }
}
