using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTerminalMouseReporting(bool pixel = false)
    {
        // Frozen Ghostty surface.test.ts:625, real local native application
        // mouse bytes using the real Linux PTY and a fixed inert local recorder.
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("This fixture requires the real Linux PTY and local Python.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "workspace.sqlite"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        const string project = "native-terminal-mouse-fixture";
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Local", "Native terminal mouse", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var relay = fixture.Root.CreateSubdirectory("relay");
        var executable = Path.Combine(relay.FullName, "inert-mouse-recorder");
        var capture = Path.Combine(relay.FullName, "input.bin");
        // This fixture only relays finite predeclared output bytes from its
        // own directory to the PTY and records received input verbatim. It
        // does not interpret terminal input, launch commands or use sockets.
        File.WriteAllText(executable, """
            #!/usr/bin/python3
            import os, pathlib, select, termios, time, tty
            base = pathlib.Path(__file__).parent
            limit = time.monotonic() + 25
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
        const string shellVariable = "LIBERCODE_TERMINAL_SHELL";
        var originalShell = Environment.GetEnvironmentVariable(shellVariable);
        Environment.SetEnvironmentVariable(shellVariable, executable);
        var step = 0;
        var consumed = 0;
        vm.IsTerminalOpen = true;
        var drawer = new TerminalDrawer { DataContext = vm };
        var window = new Window { Width = 1360, Height = 420, Content = drawer };
        try
        {
            window.Show();
            window.Activate();
            Pump(160);
            var add = drawer.FindControl<Button>("TerminalAddButton")!;
            Require(window.IsActive && add.IsEffectivelyVisible, "native drawer exposes its real local terminal action");
            Click(window, add);
            WaitFor(() => vm.ActiveTerminal is not null, "native Add Terminal activates the real project tab");
            var tab = vm.ActiveTerminal!;
            var startup = (Task<InteractivePtySession>)typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab)!;
            WaitFor(() => startup.IsCompletedSuccessfully && tab.ScreenBuffer.Title == "fixture-ready",
                "the fixed byte recorder is alive and raw in the actual locally launched terminal");
            var session = startup.Result;
            Require(session.Kind == InteractiveTerminalKind.LinuxNativePty && session.WorkingDirectory == checkout.FullName &&
                vm.Terminals.Contains(tab) && tab.RemoteHost is null, "production created the exact verified Linux local PTY owner");
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native test clipboard.");
            Require(ReferenceEquals(canvas.Session, tab) && ReferenceEquals(session.Buffer, tab.ScreenBuffer) &&
                canvas.IsEffectivelyVisible && canvas.Focus(), "actual terminal drawer mounts the focused owning native PTY");
            const string selected = "SELECT_EXACT_OUTPUT";
            Send(selected + "\u001b[3;4H");
            Send("\u001b[6n");
            ExactAscii("\u001b[3;4R", "a real DSR traverses the actual session and its own transport");
            var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
            var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
            Point Cell(int col, int row, double dx = 0)
            {
                var point = canvas.TranslatePoint(new Point(14 + (col + .5) * width + dx, 10 + (row + .5) * height), window)
                    ?? throw new InvalidOperationException("Missing native terminal coordinates.");
                Require(ReferenceEquals(window.InputHitTest(point), canvas), "the mounted terminal owns the real physical mouse point");
                return point;
            }

            SelectOutput(RawInputModifiers.None);
            Silent("before app opt-in, native selection and motion emit no mouse bytes");
            Console.WriteLine("Native terminal mouse preflight: owned DSR and exact mode-off native selection.");

            Send("\u001b[?1003h\u001b[?1006h");
            if (pixel)
            {
                // Two actual points in the same cell, separated by three integral
                // display pixels. Both are strictly inside the visible grid.
                Require(window.RenderScaling == 1 && width > 6 && height > 6,
                    "pixel fixture uses the real unit-scale mounted grid");
                var x = (int)Math.Ceiling(7 * width) + 1;
                var y = (int)Math.Ceiling(3 * height) + 1;
                Require((int)((x + 3.25) / width) == 7 && (int)((y + .25) / height) == 3,
                    "both pixel points occupy the exact same native cell");
                Point Pixel(int dx)
                {
                    var point = canvas.TranslatePoint(new Point(14 + x + dx + .25, 10 + y + .25), window)
                        ?? throw new InvalidOperationException("Missing pixel coordinates.");
                    Require(ReferenceEquals(window.InputHitTest(point), canvas), "actual mounted pixel hit");
                    return point;
                }
                string PixelFrame(int button, int dx, char suffix = 'M') =>
                    FormattableString.Invariant($"\u001b[<{button};{x + dx + 1};{y + 1}{suffix}");
                window.MouseMove(Pixel(0));
                ExactAscii("\u001b[<35;8;4M", "SGR cell control before pixel opt-in");
                window.MouseMove(Pixel(3));
                Silent("SGR cell control deduplicates a differing pixel in the same cell");
                Console.WriteLine("Native pixel mouse preflight: actual owned raw PTY, same-cell real physical hits, exact SGR cell control.");
                Send("\u001b[?1016h");
                window.MouseDown(Pixel(0), MouseButton.Left);
                WaitFor(() => Bytes().Length > consumed, "actual post-1016 physical press reached the PTY");
                Pump(110);
                if (Bytes().AsSpan(consumed).SequenceEqual("\u001b[<0;8;4M"u8))
                    Console.WriteLine("Native pixel mouse old outcome: DEC 1016 press still emitted the exact legacy SGR cell coordinates.");
                ExactAscii(PixelFrame(0, 0), "native pixel mouse red: DEC 1016 press must report the exact pixel coordinate, not cell coordinates");
                window.MouseMove(Pixel(3), RawInputModifiers.LeftMouseButton);
                ExactAscii(PixelFrame(32, 3), "same-cell different-pixel held motion is delivered");
                window.MouseMove(Pixel(3), RawInputModifiers.LeftMouseButton);
                Silent("identical pixel held motion is deduplicated");
                window.MouseUp(Pixel(3), MouseButton.Left);
                ExactAscii(PixelFrame(0, 3, 'm'), "release reports the exact actual pixel");

                // Hold this fixture's real PTY transport gate, not a mocked
                // sender. Verify an actual async waiter exists before the ABA.
                var gate = (SemaphoreSlim)typeof(InteractivePtySession).GetField("_writeGate", hidden)!.GetValue(session)!;
                var asyncHead = typeof(SemaphoreSlim).GetField("m_asyncHead", hidden)
                    ?? throw new InvalidOperationException("Missing actual runtime semaphore waiter metadata.");
                var pendingReports = typeof(TerminalCanvas).GetField("_mouseReportsPending", hidden)!;
                var attachment = typeof(TerminalCanvas).GetField("_terminalAttachmentVisit", hidden)!;
                WaitFor(() => (int)pendingReports.GetValue(canvas)! == 0,
                    "earlier pixel reports have settled");
                Require(gate.Wait(0), "actual fixture write gate can be held without another operation");
                var attachmentBefore = attachment.GetValue(canvas);
                var originalBounds = canvas.Bounds;
                try
                {
                    Require(asyncHead.GetValue(gate) is null, "no preexisting real async write waiter");
                    window.MouseMove(Pixel(0));
                    WaitFor(() => asyncHead.GetValue(gate) is not null &&
                        (int)pendingReports.GetValue(canvas)! > 0,
                        "the actual routed pixel report has passed UI ownership and is waiting at the PTY write gate");
                    drawer.IsVisible = false;
                    Require(!canvas.IsEffectivelyVisible, "actual owning mounted ancestor is hidden");
                    drawer.IsVisible = true;
                    Pump(100);
                    Require(canvas.IsEffectivelyVisible && ReferenceEquals(drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas"), canvas) &&
                        ReferenceEquals(canvas.Session, tab) && Equals(attachment.GetValue(canvas), attachmentBefore) &&
                        canvas.Bounds == originalBounds && canvas.Focus() && canvas.IsFocused && window.IsActive,
                        "same canvas attachment, tab, size and focus are genuinely restored before releasing actual gate");
                    WaitFor(() => asyncHead.GetValue(gate) is null && (int)pendingReports.GetValue(canvas)! == 0,
                        "the canceled real write waiter retires while the gate remains held");
                    Require(gate.CurrentCount == 0 && Bytes().Length == consumed,
                        "old pixel visit cannot write or release the gate it never acquired");
                }
                finally { gate.Release(); }
                Silent("hidden/shown actual owner does not replay its old pending pixel");
                window.MouseMove(Pixel(3));
                ExactAscii(PixelFrame(35, 3), "fresh exact physical pixel still reaches the same restored PTY");
                Console.WriteLine("Native pixel mouse retirement accepted: actual queued PTY gate waiter canceled across same-canvas hide/show; fresh exact pixel delivered.");

                // Exercise actual synchronous capture-loss reentry during the
                // production release. Retire the exact held visit and restore
                // all ordinary owner predicates before that release resumes.
                window.MouseDown(Pixel(0), MouseButton.Left);
                ExactAscii(PixelFrame(0, 0), "exact physical press before release reentry");
                var reentryAttachment = attachment.GetValue(canvas);
                var reentryBounds = canvas.Bounds;
                var reentered = false;
                void OnRealCaptureLoss(object? sender, PointerCaptureLostEventArgs args)
                {
                    if (reentered) return;
                    Require(ReferenceEquals(args.Source, canvas) && args.Pointer.Captured is null &&
                        typeof(TerminalCanvas).GetField("_mouseDown", hidden)!.GetValue(canvas) is null,
                        "real physical release has cleared its old press and synchronously lost canvas capture");
                    reentered = true;
                    canvas.IsVisible = false;
                    Require(!canvas.IsEffectivelyVisible, "capture-loss reentry hides the actual canvas");
                    canvas.IsVisible = true;
                    Require(canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, tab) &&
                        Equals(attachment.GetValue(canvas), reentryAttachment) && canvas.Bounds == reentryBounds &&
                        canvas.Focus() && canvas.IsFocused && window.IsActive &&
                        ReferenceEquals(window.InputHitTest(Pixel(0)), canvas),
                        "capture-loss reentry restores the exact ordinary pixel owner before release resumes");
                    Console.WriteLine("Native pixel mouse direct capture loss: exact physical release restored same-canvas owner before returning.");
                }
                // Installed Avalonia 12.2 registers PointerCaptureLostEvent
                // as Direct, unlike the bubbling PointerReleasedEvent.
                canvas.AddHandler(InputElement.PointerCaptureLostEvent, OnRealCaptureLoss,
                    RoutingStrategies.Direct, handledEventsToo: true);
                try { window.MouseUp(Pixel(0), MouseButton.Left); }
                finally { canvas.RemoveHandler(InputElement.PointerCaptureLostEvent, OnRealCaptureLoss); }
                Require(reentered, "actual routed release invoked the synchronous capture-loss reentry");
                Silent("old physical release cannot acquire a pixel visit after synchronous owner retirement");
                window.MouseDown(Pixel(3), MouseButton.Left);
                ExactAscii(PixelFrame(0, 3), "new owned physical press after reentry");
                window.MouseUp(Pixel(3), MouseButton.Left);
                ExactAscii(PixelFrame(0, 3, 'm'), "new owned physical release after reentry");
                Console.WriteLine("Native pixel mouse release reentry accepted: actual capture-loss hide/show refuses the old release; fresh press and release exact.");
                SelectOutput(RawInputModifiers.Shift);
                Send("\u001b[?1006l"); // Inactive cell mode reset must not change the active pixel mode.
                window.MouseMove(Pixel(0));
                ExactAscii(PixelFrame(35, 0), "inactive SGR reset does not retire pixel mode");
                Send("\u001b[?1006h");
                window.MouseMove(Pixel(3));
                ExactAscii("\u001b[<35;8;4M", "explicit SGR mode switches back to cell coordinates");
                Send("\u001b[?1016h\u001b[?1002;1006;1016l\u001b[?1000h");
                window.MouseDown(Pixel(0), MouseButton.Left);
                Exact([27, 91, 77, 32, 40, 36], "frozen all-mode reset restores legacy cell press");
                window.MouseUp(Pixel(3), MouseButton.Left);
                Exact([27, 91, 77, 35, 40, 36], "frozen all-mode reset restores legacy cell release");
                Send("\u001b[?1000l");
                SelectOutput(RawInputModifiers.None);
                Require(!tab.HasInputFeedback && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "only original inert fixture receives the explicit mouse bytes");
                Console.WriteLine("Native pixel mouse accepted: exact DEC 1016 same-cell pixel press/motion/release, SGR and legacy reset, Shift selection retained.");
                return;
            }
            window.MouseMove(Cell(7, 3, -.75));
            ExactAscii("\u001b[<35;8;4M", "W1064 red: first real SGR application motion at the frozen cell reaches the owning PTY.");
            window.MouseMove(Cell(7, 3, .75));
            Silent("a different physical point within the same cell does not duplicate SGR motion");

            window.MouseDown(Cell(7, 3, -.50), MouseButton.Left);
            ExactAscii("\u001b[<0;8;4M", "a genuine press is emitted even at the same location");
            window.MouseMove(Cell(7, 3, .50), RawInputModifiers.LeftMouseButton);
            ExactAscii("\u001b[<32;8;4M", "held-button motion is emitted independently");
            window.MouseMove(Cell(7, 3, -.25), RawInputModifiers.LeftMouseButton);
            Silent("same-cell held motion is also deduplicated");
            window.MouseUp(Cell(7, 3, -.25), MouseButton.Left);
            ExactAscii("\u001b[<0;8;4m", "a genuine release is emitted and clears the pressed state");
            window.MouseMove(Cell(7, 3, .25));
            ExactAscii("\u001b[<35;8;4M", "after the real press/release action, identical unheld mouse motion is admitted again");

            SelectOutput(RawInputModifiers.Shift);
            Silent("Shift still selects and copies without forwarding report bytes while application mode is active");

            Send("\u001b[?1006l");
            CaptureLegacy(utf8: false);
            Send("\u001b[?1005h");
            CaptureLegacy(utf8: true);
            Send("\u001b[?1005l");
            CaptureLegacy(utf8: false);
            Send("\u001b[?1003l");
            window.MouseMove(Cell(7, 3, -.50));
            Silent("standard mode reset immediately restores non-reporting pointer behavior");
            Require(!tab.HasInputFeedback && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "native input is exact bytes to the original fixture and does not create any conversation activity");
            Console.WriteLine("Native terminal mouse: frozen SGR dedupe and press reset, legacy versus UTF-8 bytes, Shift selection retained.");

            void CaptureLegacy(bool utf8)
            {
                Require(tab.ScreenBuffer.GetSnapshot(0).Columns >= 96, "the actual canvas has room for frozen byte 0x80 coordinate");
                var press = utf8 ? new byte[] { 27, 91, 77, 32, 194, 128, 36 } : [27, 91, 77, 32, 128, 36];
                var motion = utf8 ? new byte[] { 27, 91, 77, 64, 194, 128, 36 } : [27, 91, 77, 64, 128, 36];
                var release = utf8 ? new byte[] { 27, 91, 77, 35, 194, 128, 36 } : [27, 91, 77, 35, 128, 36];
                window.MouseDown(Cell(95, 3, -.75), MouseButton.Left);
                Exact(press, "real legacy family press at one-based x96");
                window.MouseMove(Cell(95, 3, .75), RawInputModifiers.LeftMouseButton);
                Exact(motion, "frozen x96 held motion has exact raw or UTF-8 bytes, independently of the previous encoding");
                window.MouseMove(Cell(95, 3, -.5), RawInputModifiers.LeftMouseButton);
                Silent("same-cell same-encoding legacy family motion remains deduplicated");
                window.MouseUp(Cell(95, 3, -.5), MouseButton.Left);
                Exact(release, "the same legacy family release writes the exact bytes");
            }

            void SelectOutput(RawInputModifiers modifier)
            {
                clipboard.SetTextAsync("clipboard sentinel").GetAwaiter().GetResult();
                window.MouseDown(Cell(0, 0), MouseButton.Left, modifier);
                window.MouseMove(Cell(selected.Length - 1, 0), modifier | RawInputModifiers.LeftMouseButton);
                window.MouseUp(Cell(selected.Length - 1, 0), MouseButton.Left, modifier);
                var copy = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control | RawInputModifiers.Shift;
                window.KeyPress(Key.C, copy, PhysicalKey.C, "C");
                window.KeyRelease(Key.C, copy, PhysicalKey.C, "C");
                WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == selected,
                    "ordinary or Shift-forced selection copies the exact screen text via the native clipboard route");
                Silent("drag selection and copy do not write terminal mouse/input bytes");
            }

            void Send(string output)
            {
                var target = Path.Combine(relay.FullName, "output-" + ++step);
                File.WriteAllBytes(target + ".tmp", Encoding.ASCII.GetBytes(output));
                File.Move(target + ".tmp", target);
                var ack = "fixture-step-" + step;
                WaitFor(() => tab.ScreenBuffer.Title == ack, "the local PTY fed and parsed the exact legitimate fixture output");
            }
            byte[] Bytes() => File.Exists(capture) ? File.ReadAllBytes(capture) : [];
            void ExactAscii(string frame, string message) => Exact(Encoding.ASCII.GetBytes(frame), message);
            void Exact(byte[] frame, string message)
            {
                WaitFor(() => Bytes().Length > consumed, message);
                Pump(110);
                var bytes = Bytes();
                Require(bytes.AsSpan(consumed).SequenceEqual(frame), message + " (one exact byte frame)");
                consumed = bytes.Length;
            }
            void Silent(string message)
            {
                Pump(130);
                Require(Bytes().Length == consumed, message);
            }
        }
        finally
        {
            File.WriteAllText(Path.Combine(relay.FullName, "stop"), "");
            Environment.SetEnvironmentVariable(shellVariable, originalShell);
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
