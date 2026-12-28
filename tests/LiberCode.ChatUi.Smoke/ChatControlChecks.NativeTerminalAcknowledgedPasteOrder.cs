using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen terminalInputWriter.test.ts:54. The native transport serializes
    // one independently bounded frame per completion, with a distinct
    // opener/closer. No browser RPC acknowledgement or schema is claimed.
    internal static void NativeTerminalAcknowledgedPasteOrder()
    {
        Require(OperatingSystem.IsLinux(), "Linux Headless native terminal fixture");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string open = "\x1b[200~", close = "\x1b[201~";
        var payload = new string('p', 70_000);
        var expected = new[] { "a", open, payload[..65_536], payload[65_536..], close, "b", "c" };
        using var tab = new TerminalTab("same-id", "Original inert frame owner", "");
        using var other = new TerminalTab("same-id", "Independent inert frame owner", "");
        using var sink = new AcknowledgedPasteFrames();
        using var peer = new AcknowledgedPasteFrames();
        using var firstSession = Wire(tab, sink);
        using var peerSession = Wire(other, peer);
        var canvas = new TerminalCanvas { Session = tab };
        var otherCanvas = new TerminalCanvas { Session = other };
        var panes = new Grid { RowDefinitions = new RowDefinitions("*,*"), Children = { canvas, otherCanvas } };
        Grid.SetRow(otherCanvas, 1);
        var window = new Window { Width = 720, Height = 480, Content = panes };
        window.Show(); window.Activate();
        try
        {
            Pump(120);
            tab.ScreenBuffer.FeedText("\x1b[?2004h");
            var point = canvas.TranslatePoint(new Point(25, 22), window) ??
                throw new InvalidOperationException("Missing actual mounted canvas coordinates");
            Require(ReferenceEquals(window.InputHitTest(point), canvas), "the original canvas owns actual physical hit");
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            WaitFor(() => window.IsActive && canvas.IsFocused &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas) && canvas.IsEffectivelyVisible &&
                otherCanvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, tab) && ReferenceEquals(otherCanvas.Session, other),
                "actual first local native surface focused with a separately mounted same-ID silent peer");
            Require(tab.ScreenBuffer.BracketedPasteMode && !other.ScreenBuffer.BracketedPasteMode &&
                sink.Offered.Length == 0 && peer.Offered.Length == 0 && Inert(tab) && Inert(other),
                "only the exact first injected inert owner is in bracketed paste mode");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing Headless clipboard");
            clipboard.SetTextAsync(payload).GetAwaiter().GetResult();
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == payload, "exact frozen 70,000-byte clipboard");
            var attachment = typeof(TerminalCanvas).GetField("_inputAttachment", hidden)!.GetValue(canvas)!;
            var tail = attachment.GetType().GetField("_tail", hidden)!;
            Task CurrentTail() => (Task)tail.GetValue(attachment)!;
            var initial = CurrentTail();
            window.KeyTextInput("a");
            WaitFor(() => sink.Offered.Length == 1, "first actual ordinary key reached the held inert transport");
            Require(FramePrefix(sink.Offered, 1) && sink.Committed.Length == 0 && peer.Offered.Length == 0,
                "only the exact a frame is offered, not yet committed");
            window.KeyPress(Key.V, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.V, null);
            window.KeyRelease(Key.V, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.V, null);
            var paste = CurrentTail();
            Require(!ReferenceEquals(initial, paste) && !paste.IsCompleted,
                "actual physical paste starts a separate pending input attachment task");
            window.KeyTextInput("b");
            var afterB = CurrentTail();
            window.KeyTextInput("c");
            var afterC = CurrentTail();
            Pump(90);
            Require(!ReferenceEquals(paste, afterB) && !ReferenceEquals(afterB, afterC) &&
                !paste.IsCompleted && !afterB.IsCompleted && !afterC.IsCompleted &&
                FramePrefix(sink.Offered, 1) && sink.Committed.Length == 0 && peer.Offered.Length == 0,
                "actual two later text entries are queued; only the original a frame has reached the held transport");
            Console.WriteLine("Native terminal acknowledged paste preflight: exact physical a pending, 70000-byte bracket clipboard, b/c real queued tails and silent peer.");

            for (var i = 0; i < expected.Length; i++)
            {
                var index = i;
                WaitFor(() => sink.Offered.Length >= index + 1,
                    $"exact next native frame {index + 1} reached the inert transport");
                Pump(60);
                Require(FramePrefix(sink.Offered, index + 1) && FramePrefix(sink.Committed, index) &&
                    !sink.IsReleased(index) && peer.Offered.Length == 0 && peer.Committed.Length == 0 &&
                    canvas.IsFocused && ReferenceEquals(canvas.Session, tab),
                    $"only frame {index + 1} offered before its own completion; exact earlier committed prefix; no replay or peer bytes");
                if (i < 5)
                    Require(!paste.IsCompleted && !afterB.IsCompleted && !afterC.IsCompleted,
                        "the actual paste and both later text entries remain queued through its held opener, payloads and closer");
                sink.Release(index);
                WaitFor(() => sink.Committed.Length >= index + 1, $"held native frame {index + 1} acknowledged");
                Require(FramePrefix(sink.Committed, index + 1), "only the explicitly released next frame was committed");
                if (index == 4)
                    Console.WriteLine("Native terminal acknowledged paste frames: separate opener, exact 65536/4464 payloads, closer each awaited; b/c not offered before closing completion.");
            }
            WaitFor(() => paste.IsCompletedSuccessfully && afterB.IsCompletedSuccessfully && afterC.IsCompletedSuccessfully,
                "the exact native clipboard and both later attachment tasks settle");
            Pump(100);
            Require(FramePrefix(sink.Offered, expected.Length) && FramePrefix(sink.Committed, expected.Length) &&
                sink.Committed.SelectMany(bytes => bytes).SequenceEqual(Encoding.ASCII.GetBytes("a" + open + payload + close + "bc")) &&
                peer.Offered.Length == 0 && peer.Committed.Length == 0 &&
                ReferenceEquals(canvas.Session, tab) && ReferenceEquals(otherCanvas.Session, other) &&
                canvas.IsFocused && !tab.HasInputFeedback && !other.HasInputFeedback && Inert(tab) && Inert(other),
                "exact complete native byte order a/open/payload/close/b/c and independent silent peer");
            Console.WriteLine("Native terminal acknowledged paste accepted: each held native frame released separately, a then balanced 70000-byte paste then b/c, exact endpoint and no replay.");
        }
        finally
        {
            sink.Dispose();
            peer.Dispose();
            window.Close();
        }

        bool FramePrefix(byte[][] actual, int count) => actual.Length == count &&
            actual.Select((bytes, index) => bytes.SequenceEqual(Encoding.ASCII.GetBytes(expected[index]))).All(exact => exact);
        static bool Inert(TerminalTab terminal) => terminal.WorkingDirectory is null && terminal.RemoteHost is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(terminal) is null;
        static InteractivePtySession Wire(TerminalTab owner, AcknowledgedPasteFrames transport)
        {
            // Fixed descriptor only; constructor captures inert transport
            // without invoking any connection, process, shell or provider API.
            var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
                "offline-fixture", "/fixture", registered: true)
                ?? throw new InvalidOperationException("Missing synthetic descriptor");
            var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
                [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
            var session = (InteractivePtySession)ctor.Invoke([owner.Id, plan, transport, Array.Empty<byte>(), owner.ScreenBuffer]);
            typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(owner, Task.FromResult(session));
            return session;
        }
    }

    private sealed class AcknowledgedPasteFrames : ITerminalPtyTransport
    {
        private sealed record Offer(byte[] Bytes, TaskCompletionSource Release);
        private readonly object _sync = new();
        private readonly List<Offer> _offered = [];
        private readonly List<byte[]> _committed = [];
        private readonly TaskCompletionSource<int?> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _disposed;
        public Stream Output => Stream.Null;
        public Task<int?> Completion => _exit.Task;
        public byte[][] Offered { get { lock (_sync) return _offered.Select(offer => offer.Bytes).ToArray(); } }
        public byte[][] Committed { get { lock (_sync) return _committed.ToArray(); } }
        public bool IsReleased(int index) { lock (_sync) return _offered[index].Release.Task.IsCompleted; }
        public void Release(int index)
        {
            lock (_sync)
                Require(_offered[index].Release.TrySetResult(), "each specific native frame may be released once only");
        }
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        {
            Offer offer;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_offered.Count >= 8 || bytes.Length is 0 or > 65_536)
                    throw new InvalidOperationException("Unexpected inert fixture offered frame budget");
                offer = new(bytes.ToArray(), new(TaskCreationOptions.RunContinuationsAsynchronously));
                _offered.Add(offer);
            }
            await offer.Release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            lock (_sync)
                if (!_disposed) _committed.Add(offer.Bytes);
        }
        public void Resize(int columns, int rows) { }
        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                foreach (var offer in _offered) offer.Release.TrySetResult();
            }
            _exit.TrySetResult(null);
        }
    }
}
