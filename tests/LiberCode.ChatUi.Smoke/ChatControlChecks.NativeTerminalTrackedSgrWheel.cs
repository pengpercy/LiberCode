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
    // Frozen source surface.ts:1812–1841 tracked wheel precedence; Linux SGR cells only.
    // Actual native local byte recorder; no shell command interpretation.
    internal static void NativeTerminalTrackedSgrWheel()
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
        const string project = "native-terminal-tracked-sgr-wheel";
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Local", "Native tracked SGR wheel", Selection);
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
            var cellWidth = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
            var cellHeight = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
            Require(cellWidth > 0 && cellHeight > 0, "actual terminal painted cell geometry");
            Point Cell()
            {
                // Actual painted center of row 2 / column 3 (one-based).
                var local = new Point(14 + 2.5 * cellWidth, 10 + 1.5 * cellHeight);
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
            Wheel(-1);
            Require((int)scroll.GetValue(canvas)! == 0, "ordinary wheel returns exactly to main live bottom");
            Silent("main history ownership remains local");
            Send("\x1b[?1049h\x1b[?1l\x1b[?1000;1006h");
            Require(tab.ScreenBuffer.ScrollbackCount == 0 && !tab.ScreenBuffer.ApplicationCursorKeys &&
                tab.ScreenBuffer.MouseReporting is { Tracking: TerminalMouseTracking.PressAndRelease, Encoding: TerminalMouseEncoding.Sgr } &&
                canvas.IsFocused && ReferenceEquals(canvas.Session, tab), "exact alternate SGR tracked live canvas");
            const string up = "\x1b[<64;3;2M";
            const string down = "\x1b[<65;3;2M";
            Console.WriteLine("Native tracked SGR wheel preflight: paired inert local PTYs, actual DSR, main scrollback and exact tracked alternate live owner.");
            Wheel(1);
            Pump(180);
            if (Bytes(first).Length == consumed && Bytes(peer).Length == 0)
                Console.WriteLine("Native tracked SGR wheel old outcome: physical wheel sends no bytes in an active mouse-tracking alternate screen.");
            Exact(Arrows(up, 3), "native tracked SGR wheel red: upward detent must send exact three SGR cell wheel presses");
            Wheel(-1);
            Exact(Arrows(down, 3), "downward detent sends only SGR button65 presses, never releases");
            const double fractional = 5d / 16 / 3;
            for (var i = 0; i < 3; i++) Wheel(fractional);
            Silent("fractional physical wheel does not emit early");
            Wheel(fractional);
            Exact(up, "four fractional wheel events emit one SGR cell press");
            for (var i = 0; i < 3; i++) Wheel(fractional);
            Exact(up, "retained fractional remainder emits another exact press");
            Wheel(1000);
            Exact(Arrows(up, tab.ScreenBuffer.GetSnapshot(0).Rows), "large finite wheel caps output to one viewport");
            Wheel(1, RawInputModifiers.Shift);
            Wheel(1, RawInputModifiers.Control);
            Silent("modified wheel never acquires this tracked route");
            var pad = canvas.TranslatePoint(new Point(2, 2), window) ?? throw new InvalidOperationException("Canvas not mounted");
            Require(ReferenceEquals(window.InputHitTest(pad), canvas), "physical padding is in the canvas but not a cell");
            window.MouseWheel(pad, new Vector(0, 1)); Pump(40);
            Silent("unpainted padding cannot emit mouse bytes");
            Require(editor.Focus(), "unrelated editor owns actual focus");
            Wheel(1);
            Silent("a hovered but unfocused canvas cannot emit mouse input");
            Require(canvas.Focus() && canvas.IsFocused, "local exact canvas refocused");
            Wheel(1);
            Exact(Arrows(up, 3), "fresh physical focus sends exact SGR cell wheel presses");
            Console.WriteLine("Native tracked SGR wheel bounds accepted: exact button64/65, fractions, viewport cap, modifier/padding/focus guards, silent peer.");

            var gate = (SemaphoreSlim)typeof(InteractivePtySession).GetField("_writeGate", hidden)!.GetValue(pty)!;
            var asyncHead = typeof(SemaphoreSlim).GetField("m_asyncHead", hidden)
                ?? throw new InvalidOperationException("Missing actual semaphore waiter metadata");
            var pending = typeof(TerminalCanvas).GetField("_alternateWheelPending", hidden)!;
            WaitFor(() => (int)pending.GetValue(canvas)! == 0, "all previous tracked frames settled");
            Require(gate.Wait(0) && asyncHead.GetValue(gate) is null, "hold exact real PTY gate");
            try
            {
                Wheel(-1);
                WaitFor(() => asyncHead.GetValue(gate) is not null && (int)pending.GetValue(canvas)! > 0,
                    "actual tracked wheel waits for the original real PTY gate");
                Send("\x1b[?1000l\x1b[?1000h");
                Require(tab.ScreenBuffer.MouseReporting is { Tracking: TerminalMouseTracking.PressAndRelease, Encoding: TerminalMouseEncoding.Sgr } &&
                    ReferenceEquals(canvas.Session, tab) && canvas.IsFocused, "same public tracking mode restored before gate release");
            }
            finally { gate.Release(); }
            WaitFor(() => (int)pending.GetValue(canvas)! == 0, "old exact mouse revision settled");
            Silent("outer gate rejects old tracked mode ABA bytes");
            Wheel(-1);
            Exact(Arrows(down, 3), "fresh exact tracked frame after outer mode ABA");
            Console.WriteLine("Native tracked SGR wheel outer gate accepted: actual tracked waiter rejects restored mode revision, fresh exact press.");

            var native = typeof(InteractivePtySession).GetField("_native", hidden)!.GetValue(pty)
                ?? throw new InvalidOperationException("Missing actual Linux native transport");
            var inner = (SemaphoreSlim)native.GetType().GetField("_writer", hidden)!.GetValue(native)!;
            Require(native.GetType().Name == "MacPtyTransport" &&
                native.GetType().GetField("_framed", hidden)!.GetValue(native) is not null,
                "actual Linux framed native transport has a separate writer gate");
            WaitFor(() => (int)pending.GetValue(canvas)! == 0 && gate.CurrentCount == 1 &&
                inner.CurrentCount == 1 && asyncHead.GetValue(inner) is null, "both real writer gates settled");
            Require(inner.Wait(0), "hold the exact inner framed writer, leaving outer gate available");
            try
            {
                Wheel(-1);
                WaitFor(() => gate.CurrentCount == 0 && asyncHead.GetValue(gate) is null &&
                    asyncHead.GetValue(inner) is not null && (int)pending.GetValue(canvas)! > 0,
                    "actual tracked wheel owns outer gate and awaits distinct framed writer");
                Send("\x1b[?1006l\x1b[?1006h");
                Require(tab.ScreenBuffer.MouseReporting.Encoding == TerminalMouseEncoding.Sgr &&
                    ReferenceEquals(canvas.Session, tab) && canvas.IsFocused && gate.CurrentCount == 0 &&
                    inner.CurrentCount == 0 && asyncHead.GetValue(inner) is not null,
                    "same public encoding restored while the inner actual gate is held");
                Silent("no packet ahead of framed writer");
            }
            finally { inner.Release(); }
            WaitFor(() => (int)pending.GetValue(canvas)! == 0 && gate.CurrentCount == 1 &&
                inner.CurrentCount == 1 && asyncHead.GetValue(inner) is null, "stale receipt settles at packet admission");
            Silent("inner writer rejects stale tracked encoding ABA despite same owner");
            Wheel(-1);
            Exact(Arrows(down, 3), "fresh exact tracked frame traverses both gates");
            Console.WriteLine("Native tracked SGR wheel inner writer accepted: actual distinct writer rejects restored encoding revision, fresh exact presses.");

            WaitFor(() => (int)pending.GetValue(canvas)! == 0, "previous tracked write settled");
            Require(gate.Wait(0) && asyncHead.GetValue(gate) is null, "hold real gate for owner visibility ABA");
            var priorAttachment = attachment.GetValue(canvas);
            try
            {
                Wheel(1);
                WaitFor(() => asyncHead.GetValue(gate) is not null && (int)pending.GetValue(canvas)! > 0,
                    "tracked wheel waits before exact ancestor retirement");
                drawer.IsVisible = false;
                Require(!canvas.IsEffectivelyVisible, "actual ancestor hidden");
                drawer.IsVisible = true;
                Pump(80);
                Require(ReferenceEquals(drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas"), canvas) &&
                    ReferenceEquals(canvas.Session, tab) && Equals(attachment.GetValue(canvas), priorAttachment) &&
                    canvas.IsEffectivelyVisible && canvas.Focus() && canvas.IsFocused,
                    "same exact canvas and attachment restore while actual gate held");
                WaitFor(() => asyncHead.GetValue(gate) is null && (int)pending.GetValue(canvas)! == 0,
                    "retired tracked visit cancels exact real waiter");
                Require(gate.CurrentCount == 0, "retired waiter never acquires held PTY gate");
                Silent("old tracked visit cannot write to same or replacement owner");
            }
            finally { gate.Release(); }
            Wheel(1);
            Exact(Arrows(up, 3), "fresh exact tracked wheel after owner visibility ABA");
            Console.WriteLine("Native tracked SGR wheel owner accepted: actual queued waiter canceled across same canvas visibility ABA, fresh exact presses.");

            // A same-grid layout change must also retire the admitted physical
            // cell, even if its original mounted size is restored first.
            WaitFor(() => (int)pending.GetValue(canvas)! == 0, "previous owner control settled");
            Require(gate.Wait(0) && asyncHead.GetValue(gate) is null, "hold real gate for tracked canvas geometry ABA");
            var originalWidth = window.Width;
            var size = canvas.Bounds.Size;
            var grid = tab.ScreenBuffer.GetSnapshot(0);
            var spare = size.Width - 28 - grid.Columns * cellWidth;
            var change = spare >= 2 ? -1 : 1;
            try
            {
                Wheel(1);
                WaitFor(() => asyncHead.GetValue(gate) is not null && (int)pending.GetValue(canvas)! > 0,
                    "actual tracked waiter admitted before geometry change");
                window.Width = originalWidth + change;
                Pump(120);
                Require(canvas.Bounds.Size != size && ReferenceEquals(canvas.Session, tab) &&
                    tab.ScreenBuffer.GetSnapshot(0) is { } moved && moved.Columns == grid.Columns && moved.Rows == grid.Rows,
                    "actual mounted cell viewport changes without changing the terminal grid");
                window.Width = originalWidth;
                Pump(120);
                Require(canvas.Bounds.Size == size && ReferenceEquals(canvas.Session, tab) &&
                    Equals(attachment.GetValue(canvas), priorAttachment) && canvas.Focus() && canvas.IsFocused &&
                    tab.ScreenBuffer.GetSnapshot(0) is { } restored && restored.Columns == grid.Columns && restored.Rows == grid.Rows,
                    "same exact mounted geometry and attachment restore while gate held");
                WaitFor(() => asyncHead.GetValue(gate) is null && (int)pending.GetValue(canvas)! == 0,
                    "geometry visit cancels actual queued wheel even with same grid");
                Require(gate.CurrentCount == 0, "retired geometry waiter never acquires held PTY gate");
                Silent("old tracked cell cannot replay after geometry ABA");
            }
            finally { gate.Release(); }
            Wheel(1);
            Exact(Arrows(up, 3), "fresh exact tracked frame after geometry ABA");
            Console.WriteLine("Native tracked SGR wheel geometry accepted: actual same-grid canvas resize ABA cancels old cell, fresh exact presses.");

            // Exact mode precedence and deliberately unsupported encodings.
            Send("\x1b[?1006l");
            Require(tab.ScreenBuffer.MouseReporting is { Tracking: TerminalMouseTracking.PressAndRelease, Encoding: TerminalMouseEncoding.Legacy },
                "actual legacy tracking mode");
            Wheel(1); Silent("legacy wheel remains unsupported, no cursor fallback");
            Send("\x1b[?1016h");
            Require(tab.ScreenBuffer.MouseReporting.Encoding == TerminalMouseEncoding.SgrPixels, "actual pixel mode");
            Wheel(1); Silent("pixel wheel remains unsupported, no cursor fallback");
            Send("\x1b[?1016l\x1b[?1006h");
            Wheel(1); Exact(Arrows(up, 3), "fresh SGR cell tracking takes priority again");
            Send("\x1b[?1000l");
            Wheel(1); Exact(Arrows("\x1b[A", 3), "tracking off preserves ordinary alternate arrow route");
            Send("\x1b[?1h");
            Wheel(-1); Exact(Arrows("\x1bOB", 3), "tracking off preserves application cursor arrow route");
            Send("\x1b[?1049l\x1b[?1000h");
            Require(tab.ScreenBuffer.ScrollbackCount >= 12 && (int)scroll.GetValue(canvas)! == 0,
                "main history restores at live bottom with SGR mouse tracking");
            Wheel(1); Exact(Arrows(up, 3), "main live tracked wheel sends SGR presses instead of scrolling history");
            Require((int)scroll.GetValue(canvas)! == 0, "tracked main live viewport remains at bottom");

            // Paging the local history and returning to the live bottom
            // retires an admitted cell even if focus, owner, and mode match.
            WaitFor(() => (int)pending.GetValue(canvas)! == 0, "previous tracked main frame settled");
            Require(gate.Wait(0) && asyncHead.GetValue(gate) is null, "hold real gate for main history ABA");
            try
            {
                Wheel(1);
                WaitFor(() => asyncHead.GetValue(gate) is not null && (int)pending.GetValue(canvas)! > 0,
                    "actual tracked main waiter admitted before paging");
                window.KeyPress(Key.PageUp, RawInputModifiers.Shift, PhysicalKey.PageUp, null);
                window.KeyRelease(Key.PageUp, RawInputModifiers.Shift, PhysicalKey.PageUp, null);
                Pump(65);
                Require((int)scroll.GetValue(canvas)! > 0 && canvas.IsFocused && ReferenceEquals(canvas.Session, tab),
                    "actual Shift PageUp leaves the live viewport without changing physical focus");
                window.KeyPress(Key.PageDown, RawInputModifiers.Shift, PhysicalKey.PageDown, null);
                window.KeyRelease(Key.PageDown, RawInputModifiers.Shift, PhysicalKey.PageDown, null);
                Pump(65);
                Require((int)scroll.GetValue(canvas)! == 0 && canvas.IsFocused && ReferenceEquals(canvas.Session, tab),
                    "actual Shift PageDown restores the same live viewport and focus");
                WaitFor(() => asyncHead.GetValue(gate) is null && (int)pending.GetValue(canvas)! == 0,
                    "history viewport visit cancels actual tracked waiter before release");
                Require(gate.CurrentCount == 0, "retired history waiter never acquires held PTY gate");
                Silent("old tracked cell cannot replay after live viewport ABA");
            }
            finally { gate.Release(); }
            Wheel(1); Exact(Arrows(up, 3), "fresh live main tracked wheel after history ABA");
            Console.WriteLine("Native tracked SGR wheel history accepted: actual Shift paging restores live viewport but cancels old tracked cell.");
            Wheel(1, RawInputModifiers.Shift);
            Require((int)scroll.GetValue(canvas)! == 3, "Shift preserves ordinary local main history scroll");
            Silent("Shift main history stays local");
            Wheel(-1);
            Require((int)scroll.GetValue(canvas)! == 0, "explicit scrolled-back main view returns locally to bottom");
            Silent("scrolled-back ownership does not acquire application mouse route");
            Wheel(1); Exact(Arrows(up, 3), "fresh live main tracked wheel resumes exact SGR cell route");
            Send("\x1b[?1000l");
            Wheel(1);
            Require((int)scroll.GetValue(canvas)! == 3, "tracking off restores ordinary main wheel history");
            Silent("ordinary main wheel remains local");
            Require(vm.Terminals.Count == 2 && vm.Terminals.Contains(tab) && vm.Terminals.Contains(other) &&
                ReferenceEquals(vm.ActiveTerminal, tab) && vm.ComposerText == draft &&
                store.ReadComposerDraft(thread.ThreadId) == draft && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerQueue().Count == 0, "same local recorder owners and independent durable draft unchanged");
            Console.WriteLine("Native tracked SGR wheel accepted: exact physical SGR cell presses, bounded visit, owner/dual gate retirement, alternate and main precedence.");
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
