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
    // Native startup owner regression, adjacent to frozen Manager.test.ts:921.
    // The real canvas and startup writer communicate only with an injected mode
    // probe and in-memory sink. No shell, PTY broker, SSH connection or process.
    internal static void NativeStartupPasteAttachment()
    {
        Visit(retire: false);
        Visit(retire: true);

        static void Visit(bool retire)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            const int size = 140_000;
            var payload = new string('p', size);
            using var tab = new TerminalTab("startup-owner", "Inert startup paste", "");
            using var sink = new StartupPasteAttachmentSink();
            var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
                "offline-fixture", "/fixture", registered: true)!;
            var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
                [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
            using var session = (InteractivePtySession)ctor.Invoke([tab.Id, plan, sink, Array.Empty<byte>(), tab.ScreenBuffer]);
            typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));

            // Inject only the raw-mode observation; the real session itself is
            // still responsible for writing to its own transport and input gate.
            var write = typeof(InteractivePtySession).GetMethod("WriteStartupInputAsync", hidden)!
                .CreateDelegate<Func<byte[], Func<bool>?, CancellationToken, ValueTask<TerminalUserInputResult>>>(session);
            var lifetime = ((CancellationTokenSource)typeof(InteractivePtySession).GetField("_cts", hidden)!
                .GetValue(session)!).Token;
            int probeCalls = 0;
            var heldRawProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseRaw = new TaskCompletionSource<NativePtyInputMode>(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate = new NativeStartupInputGate(async token =>
            {
                if (Interlocked.Increment(ref probeCalls) == 1) return NativePtyInputMode.Canonical;
                heldRawProbe.TrySetResult();
                return await releaseRaw.Task.WaitAsync(token);
            }, write, lifetime, new StartupPasteAttachmentClock());
            typeof(InteractivePtySession).GetField("_startupInput", hidden)!.SetValue(session, gate);

            var canvas = new TerminalCanvas { Session = tab };
            var window = new Window { Content = canvas, Width = 640, Height = 420 };
            try
            {
                window.Show(); window.Activate(); Pump(120);
                Require(canvas.Focus() && ReferenceEquals(canvas.Session, tab) && !tab.ScreenBuffer.BracketedPasteMode &&
                    sink.Frames.IsEmpty && !tab.HasInputFeedback,
                    "mounted plain-input canvas is attached to the real session's injected startup gate");
                var attachment = (TerminalInputAttachment)typeof(TerminalCanvas).GetField("_inputAttachment", hidden)!
                    .GetValue(canvas)!;
                var owner = attachment.Capture();
                var ownerToken = ((CancellationTokenSource)owner).Token;
                var clipboard = window.Clipboard!;
                clipboard.SetTextAsync(payload).GetAwaiter().GetResult();
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == payload,
                    "headless clipboard has the exact long synthetic payload");
                window.KeyPress(Key.V, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.V, null);
                window.KeyRelease(Key.V, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.V, null);
                WaitFor(() => heldRawProbe.Task.IsCompletedSuccessfully,
                    "the physical paste observed initial canonical mode, then the actual startup gate awaited raw readiness");
                var drain = (TaskCompletionSource?)typeof(NativeStartupInputGate).GetField("_startupDrain", hidden)!.GetValue(gate);
                Require(drain is not null && !drain.Task.IsCompleted && Volatile.Read(ref probeCalls) >= 2 &&
                    !releaseRaw.Task.IsCompleted && sink.Frames.IsEmpty && attachment.IsCurrent(owner),
                    "the actual long startup submission exists upstream of transport and has written zero bytes");

                if (retire)
                {
                    canvas.Session = null;
                    canvas.Session = tab;
                    Require(canvas.Focus() && ReferenceEquals(canvas.Session, tab) && ownerToken.IsCancellationRequested &&
                        !attachment.IsCurrent(owner) && !ReferenceEquals(owner, attachment.Capture()),
                        "the same live terminal remount has revoked the exact old canvas attachment");
                }

                // Startup input policy deliberately lets a short physical key
                // through while the overlong line waits for raw mode.
                window.KeyTextInput("N");
                WaitFor(() => sink.Text == "N", "fresh input reaches the same endpoint before raw readiness");
                Require(!releaseRaw.Task.IsCompleted && !sink.Text.Contains('p') && !tab.HasInputFeedback,
                    "only the fresh short input has reached the sink; no prefix of the long paste");
                Console.WriteLine(retire
                    ? "native startup paste ownership preflight: actual physical paste held before transport, old canvas token cancelled by same-tab remount, fresh input accepted before raw reply"
                    : "native startup paste retained-owner preflight: actual physical paste held, fresh short input accepted before raw reply");
                releaseRaw.TrySetResult(NativePtyInputMode.Noncanonical);
                WaitFor(() => drain!.Task.IsCompletedSuccessfully, "the owned startup drain settles after the fake raw-mode reply");
                Pump(150);

                if (!retire)
                {
                    Require(sink.Text == "N" + payload,
                        "live attachment still sends its entire held startup payload exactly once after raw readiness");
                    Console.WriteLine("native startup paste retained-owner control: the still-owned startup payload is delivered once without dropping the short key");
                    return;
                }
                if (sink.Text == "N" + payload)
                    Console.WriteLine("native startup paste ownership old outcome: retired attachment's complete previously unsent long clipboard payload reached the same endpoint after remount");
                Require(sink.Text == "N" && !tab.HasInputFeedback,
                    "native startup paste ownership red: the retired attachment's not-yet-dispatched paste must not write any byte after raw readiness");
                Console.WriteLine("native startup paste ownership accepted: old unsent clipboard dropped, fresh input retained on the same endpoint");
            }
            finally
            {
                releaseRaw.TrySetResult(NativePtyInputMode.Noncanonical);
                window.Close();
            }
        }
    }

    private sealed class StartupPasteAttachmentClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        public override long GetTimestamp() => 0;
    }

    private sealed class StartupPasteAttachmentSink : ITerminalPtyTransport
    {
        private readonly TaskCompletionSource<int?> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<byte[]> Frames { get; } = new();
        public string Text => Encoding.UTF8.GetString(Frames.SelectMany(frame => frame).ToArray());
        public Stream Output => Stream.Null;
        public Task<int?> Completion => _exit.Task;
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Frames.Enqueue(data.ToArray());
            return ValueTask.CompletedTask;
        }
        public void Resize(int columns, int rows) { }
        public void Dispose() => _exit.TrySetResult(null);
    }
}
