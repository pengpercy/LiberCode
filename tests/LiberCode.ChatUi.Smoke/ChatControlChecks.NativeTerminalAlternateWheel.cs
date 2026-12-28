using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen source surface.ts:1812–1841 alternate-screen wheel dispatch.
    // Actual native local byte recorder; no shell command interpretation.
    internal static void NativeTerminalAlternateWheel()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("Local Linux inert recorder required.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string draft = "Independent unsent draft";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "workspace.sqlite"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        const string project = "native-terminal-alternate-wheel";
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Local", "Native terminal wheel", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var first = fixture.Root.CreateSubdirectory("first");
        var peer = fixture.Root.CreateSubdirectory("peer");
        Install(first); Install(peer);
        const string shellVariable = "LIBERCODE_TERMINAL_SHELL";
        var originalShell = Environment.GetEnvironmentVariable(shellVariable);
        vm.IsTerminalOpen = true;
        var drawer = new TerminalDrawer { DataContext = vm };
        var editor = new TextBox { Text = draft };
        var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { drawer, editor } };
        Grid.SetRow(editor, 1);
        var window = new Window { Width = 920, Height = 470, Content = layout };
        try
        {
            window.Show(); window.Activate(); Pump(120);
            var tab = Start(first);
            var other = Start(peer);
            vm.ActiveTerminal = tab;
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var pty = Session(tab);
            WaitFor(() => ReferenceEquals(canvas.Session, tab) && canvas.IsEffectivelyVisible && canvas.Focus() &&
                canvas.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas) && window.IsActive,
                "actual physical pane belongs to exactly the first local terminal");
            var scroll = typeof(TerminalCanvas).GetField("_scrollOffset", hidden)!;
            var attachment = typeof(TerminalCanvas).GetField("_terminalAttachmentVisit", hidden)!;
            var step = 0;
            var consumed = 0;
            void Send(string output)
            {
                var target = Path.Combine(first.FullName, "output-" + ++step);
                File.WriteAllBytes(target + ".tmp", Encoding.ASCII.GetBytes(output));
                File.Move(target + ".tmp", target);
                WaitFor(() => tab.ScreenBuffer.Title == "fixture-step-" + step,
                    "real local PTY parsed the predeclared output");
                Pump(40);
            }
            byte[] Bytes(DirectoryInfo dir)
            {
                var path = Path.Combine(dir.FullName, "input.bin");
                return File.Exists(path) ? File.ReadAllBytes(path) : [];
            }
            Point Cell()
            {
                var local = new Point(25, 22);
                var point = canvas.TranslatePoint(local, window) ?? throw new InvalidOperationException("Canvas not mounted");
                Require(ReferenceEquals(window.InputHitTest(point), canvas), "actual physical wheel hits exactly the owning canvas");
                return point;
            }
            void Wheel(double delta, RawInputModifiers mods = RawInputModifiers.None)
            {
                var point = Cell();
                window.MouseMove(point);
                window.MouseWheel(point, new Vector(0, delta), mods);
                Pump(30);
            }
            void Silent(string message)
            {
                Pump(140);
                Require(Bytes(first).Length == consumed && Bytes(peer).Length == 0, message);
            }
            void Exact(string frame, string message)
            {
                WaitFor(() => Bytes(first).Length >= consumed + frame.Length, message);
                Pump(90);
                var bytes = Bytes(first);
                Require(bytes.AsSpan(consumed).SequenceEqual(Encoding.ASCII.GetBytes(frame)) && Bytes(peer).Length == 0,
                    message + " (exact literal bytes, silent peer)");
                consumed = bytes.Length;
            }
            string Arrows(string arrow, int count) => string.Concat(Enumerable.Repeat(arrow, count));
            var screenRows = tab.ScreenBuffer.GetSnapshot(0).Rows;
            Send("\x1b[H" + string.Join("\r\n", Enumerable.Range(0, screenRows + 12).Select(i => $"line-{i:D3}")));
            Require(tab.ScreenBuffer.ScrollbackCount == 12 && (int)scroll.GetValue(canvas)! == 0, "main screen has real twelve-row history");
            Wheel(1);
            Require((int)scroll.GetValue(canvas)! == 3, "ordinary physical wheel scrolls main history by three rows");
            Silent("main screen wheel stays local");
            Send("\x1b[3;4H\x1b[6n");
            Exact("\x1b[3;4R", "exact live first PTY DSR proves transport");
            Require(vm.Terminals.Contains(tab) && vm.Terminals.Contains(other) && !ReferenceEquals(tab, other) &&
                tab.RemoteHost is null && other.RemoteHost is null && Session(other).Kind == InteractiveTerminalKind.LinuxNativePty &&
                pty.Kind == InteractiveTerminalKind.LinuxNativePty && pty.WorkingDirectory == checkout.FullName &&
                ReferenceEquals(pty.Buffer, tab.ScreenBuffer) && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                vm.ComposerText == draft, "two actual local inert PTYs, no route replacement or draft mutation");
            Send("\x1b[?1049h\x1b[?1l");
            Require(tab.ScreenBuffer.ScrollbackCount == 0 && !tab.ScreenBuffer.ApplicationCursorKeys &&
                canvas.IsFocused && ReferenceEquals(canvas.Session, tab), "actual alternate screen, ordinary cursor mode, exact mounted owner");
            Console.WriteLine("Native alternate wheel preflight: two actual local inert PTYs, main wheel scrolls three history rows, DSR exact, active alternate screen owns the wheel.");
            Wheel(1);
            Pump(180);
            if (Bytes(first).Length == consumed && Bytes(peer).Length == 0)
                Console.WriteLine("Native alternate wheel old outcome: physical wheel in the active alternate screen produces no cursor bytes.");
            Exact(Arrows("\x1b[A", 3), "native alternate wheel red: physical upward detent must send three ordinary Up cursor arrows");
            Wheel(-1);
            Exact(Arrows("\x1b[B", 3), "physical downward detent uses three Down arrows");
            const double fractional = 5d / 16 / 3;
            for (var i = 0; i < 3; ++i) Wheel(fractional);
            Silent("three fractional alternate events do not send early");
            Wheel(fractional);
            Exact("\x1b[A", "four fractional events send exactly one Up");
            for (var i = 0; i < 3; ++i) Wheel(fractional);
            Exact("\x1b[A", "retained fraction produces another row");
            Send("\x1b[?1h");
            Require(tab.ScreenBuffer.ApplicationCursorKeys, "real DECCKM mode admitted");
            Wheel(-1);
            Exact(Arrows("\x1bOB", 3), "application cursor down uses SS3");
            Wheel(1000);
            Exact(Arrows("\x1bOA", tab.ScreenBuffer.GetSnapshot(0).Rows), "large physical wheel bounded to one current viewport");
            Wheel(1, RawInputModifiers.Shift);
            Silent("Shift never acquires this alternate cursor route");
            Send("\x1b[?1000;1006h");
            Wheel(1);
            var wheelWidth = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
            var wheelHeight = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
            var wheelX = (int)((25 - 14d) / wheelWidth) + 1;
            var wheelY = (int)((22 - 10d) / wheelHeight) + 1;
            Exact(Arrows(FormattableString.Invariant($"\x1b[<64;{wheelX};{wheelY}M"), 3),
                "enabled SGR cell tracking takes priority and sends no alternate cursor arrows");
            Console.WriteLine("Native alternate wheel tracked priority accepted: exact SGR wheel presses replace cursor arrows.");
            Send("\x1b[?1000;1006l");
            Require(editor.Focus(), "actual unrelated editor focused");
            Wheel(1);
            Silent("hover without current terminal focus cannot send");
            Require(canvas.Focus(), "exact first local terminal refocused");
            Wheel(1);
            Exact(Arrows("\x1bOA", 3), "fresh owned application cursor arrows");

            var gate = (SemaphoreSlim)typeof(InteractivePtySession).GetField("_writeGate", hidden)!.GetValue(pty)!;
            var asyncHead = typeof(SemaphoreSlim).GetField("m_asyncHead", hidden)
                ?? throw new InvalidOperationException("Missing actual runtime semaphore waiter metadata");
            var pending = typeof(TerminalCanvas).GetField("_alternateWheelPending", hidden)
                ?? throw new InvalidOperationException("Missing actual alternate wheel pending state");
            WaitFor(() => (int)pending.GetValue(canvas)! == 0, "previous wheel input settled");
            Require(gate.Wait(0) && asyncHead.GetValue(gate) is null, "hold exact real PTY write gate");
            var priorAttachment = attachment.GetValue(canvas);
            try
            {
                Wheel(1);
                WaitFor(() => asyncHead.GetValue(gate) is not null && (int)pending.GetValue(canvas)! > 0,
                    "actual physical wheel is awaiting original real PTY write gate");
                drawer.IsVisible = false;
                Require(!canvas.IsEffectivelyVisible, "actual ancestor hidden");
                drawer.IsVisible = true;
                Pump(80);
                Require(ReferenceEquals(drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas"), canvas) &&
                    ReferenceEquals(canvas.Session, tab) && Equals(attachment.GetValue(canvas), priorAttachment) &&
                    canvas.IsEffectivelyVisible && canvas.Focus() && canvas.IsFocused,
                    "same canvas/owner/attachment restored while gate held");
                WaitFor(() => asyncHead.GetValue(gate) is null && (int)pending.GetValue(canvas)! == 0,
                    "retired wheel visit cancels exact real gate waiter");
                Require(gate.CurrentCount == 0, "retired waiter never acquired the held PTY gate");
                Silent("old wheel did not write or redirect");
            }
            finally { gate.Release(); }
            Wheel(1);
            Exact(Arrows("\x1bOA", 3), "fresh physical wheel after exact visibility ABA");
            Console.WriteLine("Native alternate wheel retirement accepted: real queued gate waiter canceled across same mounted ancestor hide/show, fresh arrows exact.");
            WaitFor(() => (int)pending.GetValue(canvas)! == 0, "fresh write settled");
            Require(gate.Wait(0) && asyncHead.GetValue(gate) is null, "hold same real PTY gate for mode ABA");
            try
            {
                Wheel(-1);
                WaitFor(() => asyncHead.GetValue(gate) is not null && (int)pending.GetValue(canvas)! > 0,
                    "actual queued mode-bound wheel waiter");
                Send("\x1b[?1l\x1b[?1h");
                Require(tab.ScreenBuffer.ApplicationCursorKeys && canvas.IsFocused && ReferenceEquals(canvas.Session, tab),
                    "same public application cursor state restored before gate release");
            }
            finally { gate.Release(); }
            WaitFor(() => (int)pending.GetValue(canvas)! == 0, "stale exact cursor revision retires");
            Silent("mode ABA cannot replay old arrows");
            Wheel(-1);
            Exact(Arrows("\x1bOB", 3), "fresh arrows in restored cursor mode");
            Console.WriteLine("Native alternate wheel mode ABA accepted: real held PTY gate refuses old cursor revision; fresh mode exact.");

            // Linux local PTY also serializes resize/probe/input on the
            // actual framed broker writer. A current outer gate receipt is
            // insufficient if the native writer is still held.
            var native = typeof(InteractivePtySession).GetField("_native", hidden)!.GetValue(pty)
                ?? throw new InvalidOperationException("Missing actual Linux native transport");
            var inner = (SemaphoreSlim)native.GetType().GetField("_writer", hidden)!.GetValue(native)!;
            Require(native.GetType().Name == "MacPtyTransport" &&
                native.GetType().GetField("_framed", hidden)!.GetValue(native) is not null,
                "actual Linux framed native transport has its separate writer gate");
            WaitFor(() => (int)pending.GetValue(canvas)! == 0 && gate.CurrentCount == 1 && inner.CurrentCount == 1 &&
                asyncHead.GetValue(inner) is null, "both prior actual writer gates idle");
            Require(inner.Wait(0), "hold the exact inner framed native writer, leaving outer gate available");
            try
            {
                Require(gate.CurrentCount == 1 && asyncHead.GetValue(inner) is null,
                    "inner gate alone held with no other writer receipt");
                Wheel(-1);
                WaitFor(() => gate.CurrentCount == 0 && asyncHead.GetValue(gate) is null &&
                    asyncHead.GetValue(inner) is not null && (int)pending.GetValue(canvas)! > 0,
                    "actual physical wheel owns outer gate and awaits the distinct inner framed writer");
                Send("\x1b[?1l\x1b[?1h");
                Require(tab.ScreenBuffer.ApplicationCursorKeys && ReferenceEquals(canvas.Session, tab) && canvas.IsFocused &&
                    gate.CurrentCount == 0 && inner.CurrentCount == 0 && asyncHead.GetValue(inner) is not null,
                    "actual mode ABA restores the same public cursor/owner while inner gate remains held");
                Silent("no wire packet while the exact native framed writer is still held");
            }
            finally { inner.Release(); }
            WaitFor(() => (int)pending.GetValue(canvas)! == 0 && gate.CurrentCount == 1 && inner.CurrentCount == 1 &&
                asyncHead.GetValue(inner) is null, "old physical receipt settles at the inner packet admission boundary");
            Silent("stale alternate cursor revision cannot write through the inner framed gate after mode ABA");
            Wheel(-1);
            Exact(Arrows("\x1bOB", 3), "fresh exact cursor arrows traverse both gates after inner ABA");
            Console.WriteLine("Native alternate wheel inner writer accepted: actual outer admission and separate inner queued writer refuse mode ABA; fresh frame exact.");

            WaitFor(() => (int)pending.GetValue(canvas)! == 0, "mode control write settled");
            Require(gate.Wait(0) && asyncHead.GetValue(gate) is null, "hold same gate for workspace overlay ABA");
            try
            {
                Wheel(1);
                WaitFor(() => asyncHead.GetValue(gate) is not null && (int)pending.GetValue(canvas)! > 0,
                    "physical wheel awaiting gate before workspace overlay change");
                vm.Overlay = WorkspaceOverlay.Tool;
                Require(vm.IsOverlayOpen, "real workspace modal state enters");
                vm.Overlay = WorkspaceOverlay.None;
                Require(!vm.IsOverlayOpen && canvas.IsFocused && ReferenceEquals(canvas.Session, tab),
                    "same physical focus and owner remain after workspace modal ABA");
                WaitFor(() => asyncHead.GetValue(gate) is null && (int)pending.GetValue(canvas)! == 0,
                    "workspace modal retirement cancels exact real wheel gate waiter");
                Require(gate.CurrentCount == 0, "old modal-visit waiter did not acquire held gate");
                Silent("workspace overlay ABA cannot deliver old wheel");
            }
            finally { gate.Release(); }
            Wheel(1);
            Exact(Arrows("\x1bOA", 3), "fresh exact wheel after workspace overlay ABA");
            Console.WriteLine("Native alternate wheel workspace ABA accepted: actual overlay state retires queued PTY waiter without changing physical focus.");

            WaitFor(() => (int)pending.GetValue(canvas)! == 0, "workspace control wheel settled");
            Require(gate.Wait(0) && asyncHead.GetValue(gate) is null, "hold same gate before ordinary selection press");
            try
            {
                Wheel(-1);
                WaitFor(() => asyncHead.GetValue(gate) is not null && (int)pending.GetValue(canvas)! > 0,
                    "actual wheel waiter before real terminal selection press");
                var point = Cell();
                window.MouseDown(point, MouseButton.Left);
                WaitFor(() => asyncHead.GetValue(gate) is null && (int)pending.GetValue(canvas)! == 0,
                    "actual subsequent selection press cancels old wheel visit");
                window.MouseUp(point, MouseButton.Left);
                Require(canvas.IsFocused && ReferenceEquals(canvas.Session, tab) && gate.CurrentCount == 0,
                    "selection takes ownership without focus/attachment change or gate acquisition");
                Silent("old wheel is not sent during an ordinary selection");
            }
            finally { gate.Release(); }
            Wheel(-1);
            Exact(Arrows("\x1bOB", 3), "fresh wheel after ordinary selection press");
            Console.WriteLine("Native alternate wheel selection accepted: subsequent physical selection retires queued wheel without changing focus.");

            // Main scrollback can remain nonzero until the first alternate
            // event's ResetScrollbackPosition publishes its synchronous callback.
            Send("\x1b[?1049l");
            Require(tab.ScreenBuffer.ScrollbackCount >= 12, "original main screen/history restored");
            Wheel(1);
            Require((int)scroll.GetValue(canvas)! > 0, "real main wheel moved history");
            Silent("returning main wheel remains local");
            Send("\x1b[?1049h");
            Require((int)scroll.GetValue(canvas)! > 0, "old main scroll offset exists before the actual alternate wheel");
            var viewport = typeof(TerminalCanvas).GetEvent("ScrollbackViewportChanged", hidden)!;
            var reentered = false;
            var restoreAttachment = attachment.GetValue(canvas);
            EventHandler handler = (_, _) =>
            {
                if (reentered || (int)scroll.GetValue(canvas)! != 0) return;
                reentered = true;
                drawer.IsVisible = false;
                Require(!canvas.IsEffectivelyVisible, "synchronous viewport callback retires exact owner");
                drawer.IsVisible = true;
                Require(canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, tab) &&
                    Equals(attachment.GetValue(canvas), restoreAttachment) && canvas.Focus(),
                    "synchronous viewport reentry restored same owner before wheel resumes");
            };
            viewport.GetAddMethod(true)!.Invoke(canvas, [handler]);
            try { Wheel(1); }
            finally { viewport.GetRemoveMethod(true)!.Invoke(canvas, [handler]); }
            Require(reentered, "actual wheel caused synchronous viewport callback");
            Silent("retired viewport receipt cannot send after synchronous same-owner ABA");
            Wheel(1);
            Exact(Arrows("\x1bOA", 3), "fresh exact wheel after synchronous viewport ABA");
            Console.WriteLine("Native alternate wheel reentry accepted: real viewport notification retires synchronous hide/show receipt, no old bytes.");
            Send("\x1b[?1049l");
            Wheel(-1);
            Silent("ordinary main screen stays local again");
            Require(vm.Terminals.Count == 2 && vm.Terminals.Contains(tab) && vm.Terminals.Contains(other) &&
                ReferenceEquals(vm.ActiveTerminal, tab) && vm.ComposerText == draft &&
                store.ReadComposerDraft(thread.ThreadId) == draft && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerQueue().Count == 0, "both original local owners and durable draft remain unchanged");
            Console.WriteLine("Native alternate wheel accepted: exact ordinary/application cursor arrows, bounded fractional scroll, owner/mode retirement, main history unchanged.");
        }
        finally
        {
            File.WriteAllText(Path.Combine(first.FullName, "stop"), "");
            File.WriteAllText(Path.Combine(peer.FullName, "stop"), "");
            Environment.SetEnvironmentVariable(shellVariable, originalShell);
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        TerminalTab Start(DirectoryInfo relay)
        {
            Environment.SetEnvironmentVariable(shellVariable, Path.Combine(relay.FullName, "inert-mouse-recorder"));
            var previous = vm.ActiveTerminal;
            var add = drawer.FindControl<Button>("TerminalAddButton")!;
            Require(add.IsEffectivelyVisible, "actual local terminal add button visible");
            Click(window, add);
            WaitFor(() => vm.ActiveTerminal is { } current && !ReferenceEquals(current, previous),
                "actual Add Terminal selects a distinct local terminal");
            var tab = vm.ActiveTerminal!;
            WaitFor(() => typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab) is
                Task<InteractivePtySession> { IsCompletedSuccessfully: true } &&
                tab.ScreenBuffer.Title == "fixture-ready", "fixed local recorder is alive and raw");
            return tab;
        }
        static InteractivePtySession Session(TerminalTab tab) =>
            ((Task<InteractivePtySession>)typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab)!).Result;

        static void Install(DirectoryInfo relay)
        {
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Linux recorder only.");
            var executable = Path.Combine(relay.FullName, "inert-mouse-recorder");
            File.WriteAllText(executable, """
                #!/usr/bin/python3
                import os, pathlib, select, termios, time, tty
                base = pathlib.Path(__file__).parent
                limit = time.monotonic() + 35
                assert os.isatty(0)
                tty.setraw(0, termios.TCSANOW)
                saved = b""
                step = 1
                os.write(1, b"\x1b]0;fixture-ready\x07")
                while time.monotonic() < limit and not (base / "stop").exists():
                    outbound = base / ("output-" + str(step))
                    if outbound.exists():
                        data = outbound.read_bytes()
                        os.write(1, data + b"\x1b]0;fixture-step-" + str(step).encode("ascii") + b"\x07")
                        step += 1
                    if select.select([0], [], [], 0.015)[0]:
                        chunk = os.read(0, 256)
                        if not chunk:
                            break
                        saved += chunk
                        if len(saved) > 4096:
                            raise RuntimeError("unexpected excessive fixture input")
                        pending = base / "input.tmp"
                        pending.write_bytes(saved)
                        pending.replace(base / "input.bin")
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
