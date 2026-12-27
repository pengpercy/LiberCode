using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // terminalInputWriter.test.ts:152. Run only against two private byte sinks.
    internal static void NativeInterruptedPaste()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string open = "\u001b[200~", close = "\u001b[201~";
        var payload = new string('p', 70_000);
        var chunk = payload[..65_536];
        using var tab = new TerminalTab("paste", "Original", "");
        using var next = new TerminalTab("paste", "Replacement", "");
        using var sink = new FaultingFrameSink();
        using var replacement = new FaultingFrameSink();
        // The injected transport constructor consumes only the descriptor's directory.
        // Do not invoke connection, launch, or command APIs; clipboard use is headless and local.
        var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
            "offline-fixture", "/fixture", registered: true)!;
        InteractivePtySession Wire(TerminalTab owner, FaultingFrameSink transport)
        {
            var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
                [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
            var session = (InteractivePtySession)ctor.Invoke([owner.Id, plan, transport, Array.Empty<byte>(), owner.ScreenBuffer]);
            typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(owner, Task.FromResult(session));
            return session;
        }
        using var firstSession = Wire(tab, sink);
        using var nextSession = Wire(next, replacement);
        var vm = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true) { ActiveTerminal = tab };
        var drawer = new TerminalDrawer { DataContext = vm, DrawerHeight = 260 };
        var window = new Window { Width = 700, Height = 440, Content = drawer };
        var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
        var warnings = 0;
        tab.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(tab.InputFeedback) && tab.HasInputFeedback) warnings++;
        };
        window.Show();
        try
        {
            Pump(160);
            Require(ReferenceEquals(canvas.Session, tab) && canvas.Focus() && !tab.ScreenBuffer.BracketedPasteMode,
                "the drawer has a real plain-input surface with an inert owner");
            // terminalInputWriter.test.ts:132: a real paste gesture starts a split write,
            // then a physical text-input event is queued before its first frame is rejected.
            var attachment = typeof(TerminalCanvas).GetField("_inputAttachment", hidden)!.GetValue(canvas)!;
            var tail = attachment.GetType().GetField("_tail", hidden)!;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            var firstRejectedPayload = new string('p', 140_000);
            sink.Reset(failAt: 1, hold: true);
            clipboard.SetTextAsync(firstRejectedPayload).GetAwaiter().GetResult();
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == firstRejectedPayload,
                "the physical paste starts with the exact 140,000-byte headless clipboard");
            var previous = (Task)tail.GetValue(attachment)!;
            var modifiers = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control | RawInputModifiers.Shift;
            window.KeyPress(Key.V, modifiers, PhysicalKey.V, null);
            window.KeyRelease(Key.V, modifiers, PhysicalKey.V, null);
            WaitFor(() => sink.Held.Task.IsCompletedSuccessfully, "the first 64 KiB payload frame is pending rejection");
            var heldPasteTail = (Task)tail.GetValue(attachment)!;
            Require(!ReferenceEquals(previous, heldPasteTail) && !heldPasteTail.IsCompleted &&
                sink.FirstPayload is { Length: 65_536 } attempted && attempted.All(value => value == (byte)'p') &&
                sink.Payloads == 1 && sink.Text == "" && replacement.Text == "",
                "exactly the first complete frame was attempted; no bytes were accepted");
            window.KeyTextInput("next");
            var queued = (Task)tail.GetValue(attachment)!;
            Pump(100);
            Require(!ReferenceEquals(heldPasteTail, queued) && !queued.IsCompleted &&
                sink.Payloads == 1 && sink.Text == "" && replacement.Text == "",
                "the actual later key remains queued behind the held failed frame");
            sink.Release.TrySetResult();
            Finish(heldPasteTail);
            Finish(queued);
            WaitFor(() => sink.Text == "next", "the later queued input survives the failed first payload");
            Require(sink.Payloads == 1 && sink.Text == "next" && replacement.Text == "" &&
                warnings == 0 && !tab.HasInputFeedback && ReferenceEquals(canvas.Session, tab),
                "the failed first frame is not replayed, the tail is dropped, and only the owning terminal gets later input");
            Console.WriteLine("native interrupted first paste frame: 140000 bytes; first 65536 rejected; no replay; queued next preserved");

            sink.Reset(failAt: 1);
            Finish(Paste());
            Require(sink.Payloads == 1 && sink.Text == "" && warnings == 0 && !tab.HasInputFeedback,
                "a paste with no committed payload does not report a partial write");

            sink.Reset(failAt: 2);
            Finish(Paste());
            Require(sink.Payloads == 2 && sink.Text == chunk && replacement.Text == "",
                "the second chunk failed after exactly one successful 64 KiB write, without replay");
            Require(warnings == 1 && VisibleWarning(), "partial paste must show one warning on its original terminal");
            window.KeyTextInput("N");
            WaitFor(() => sink.Text == chunk + "N", "a later key does not repeat the interrupted paste");

            sink.Reset(failAt: 0);
            Finish(Paste());
            Require(sink.Text == payload && warnings == 1 && !tab.HasInputFeedback,
                "a new successful paste clears the prior warning");
            tab.ScreenBuffer.Feed(Encoding.ASCII.GetBytes("\u001b[?2004h"));
            sink.Reset(failAt: 2);
            Finish(Paste());
            Require(sink.Text == open + chunk + close && warnings == 2 && VisibleWarning(),
                "a failed bracketed paste balances only the original frame and reports once");
            sink.Reset(failAt: 0);
            Finish(Paste());
            Require(sink.Text == open + payload + close && !tab.HasInputFeedback, "the bracketed owner recovered");

            sink.Reset(failAt: 2, hold: true);
            var interrupted = Paste();
            WaitFor(() => sink.Held.Task.IsCompletedSuccessfully, "the current owner has a pending second frame");
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            sink.Release.TrySetResult();
            Finish(interrupted);
            WaitFor(() => sink.Text == open + chunk + close + "\u0003", "the local interrupt follows the closing frame");
            Require(!tab.HasInputFeedback && warnings == 2, "an explicit interrupt is not a transmission failure");

            sink.Reset(failAt: 2, hold: true);
            var cancelled = Paste();
            WaitFor(() => sink.Held.Task.IsCompletedSuccessfully, "the old endpoint has accepted its first chunk");
            vm.ActiveTerminal = next;
            Pump(110);
            Require(ReferenceEquals(canvas.Session, next) && canvas.Focus(), "the replacement owns the same drawer slot");
            window.KeyTextInput("Z");
            WaitFor(() => replacement.Text == "Z", "input reaches the new owner before the previous paste settles");
            sink.Release.TrySetResult();
            Finish(cancelled);
            Require(sink.Text == open + chunk + close && replacement.Text == "Z" && warnings == 2 &&
                !next.HasInputFeedback && !tab.HasInputFeedback,
                "detachment suppresses late errors and never moves a payload, warning or closing bracket to the new owner");
        }
        finally { sink.Release.TrySetResult(); window.Close(); }

        Task Paste() => (Task)typeof(TerminalCanvas).GetMethod("PasteFromAsync", hidden)!
            .Invoke(canvas, [new Func<Task<string?>>(() => Task.FromResult<string?>(payload))])!;
        static void Finish(Task pending)
        {
            WaitFor(() => pending.IsCompleted, "the bounded paste settled");
            Require(pending.IsCompletedSuccessfully, "the writer absorbed the synthetic failure");
            Pump(100);
        }
        bool VisibleWarning() => tab.HasInputFeedback && drawer.GetVisualDescendants().OfType<TextBlock>()
            .Count(label => label.IsEffectivelyVisible && label.Text == tab.InputFeedback && label.Bounds.Height > 0) == 1;
    }

    private sealed class FaultingFrameSink : ITerminalPtyTransport
    {
        private readonly TaskCompletionSource<int?> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly StringBuilder _buffer = new();
        private int _failAt;
        private bool _hold;
        private byte[]? _firstPayload;
        public byte[]? FirstPayload => Volatile.Read(ref _firstPayload);
        public int Payloads { get; private set; }
        public TaskCompletionSource Held { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Text { get { lock (_buffer) return _buffer.ToString(); } }
        public Stream Output => Stream.Null;
        public Task<int?> Completion => _exit.Task;
        public void Reset(int failAt, bool hold = false)
        {
            lock (_buffer) _buffer.Clear();
            if (hold)
            {
                Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            _failAt = failAt;
            _hold = hold;
            Volatile.Write(ref _firstPayload, null);
            Payloads = 0;
        }
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
        {
            var text = Encoding.ASCII.GetString(bytes.Span);
            if (text.StartsWith('p'))
            {
                if (++Payloads == 1) Volatile.Write(ref _firstPayload, bytes.ToArray());
                if (Payloads == _failAt)
                {
                    if (_hold)
                    {
                        Held.TrySetResult();
                        await Release.Task.ConfigureAwait(false);
                    }
                    throw new IOException("in-memory frame rejected");
                }
            }
            lock (_buffer) _buffer.Append(text);
        }
        public void Resize(int columns, int rows) { }
        public void Dispose() { Release.TrySetResult(); _exit.TrySetResult(null); }
    }
}
