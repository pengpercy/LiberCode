using System.Reflection;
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
    internal static void NativeCancelLargePlainPaste()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("The opt-in fixture requires the Linux native PTY and Python 3.");
        const string variable = "LIBERCODE_TERMINAL_SHELL";
        const int frameLimit = 64 * 1024;
        var previous = Environment.GetEnvironmentVariable(variable);
        var folder = Directory.CreateTempSubdirectory("libercode-linux-plain-paste-");
        string In(string name) => Path.Combine(folder.FullName, name);
        try
        {
            var shell = In("inert-raw-reader");
            File.WriteAllText(shell, """
                #!/usr/bin/python3
                import os, pathlib, select, termios, time, tty
                end = time.monotonic() + 30
                assert os.isatty(0)
                tty.setraw(0, termios.TCSANOW)
                assert not termios.tcgetattr(0)[3] & termios.ICANON

                def publish(name, payload):
                    temp = pathlib.Path(name + '.tmp')
                    temp.write_bytes(payload)
                    temp.replace(name)

                def read(maximum):
                    remaining = end - time.monotonic()
                    if remaining <= 0 or not select.select([0], [], [], remaining)[0]:
                        raise TimeoutError('inert PTY input timed out')
                    data = os.read(0, maximum)
                    if not data:
                        raise EOFError('inert PTY input closed')
                    return data

                publish('raw-ready', b'yes')
                first = read(1)
                assert first == b'p'
                publish('first-byte', first)
                while not pathlib.Path('release-reader').exists():
                    if time.monotonic() >= end:
                        raise TimeoutError('the inert reader was not released')
                    time.sleep(0.015)
                streamed = bytearray(first)
                while b'Q' not in streamed:
                    streamed.extend(read(8192))
                    assert len(streamed) <= 3 * 65536 + 64
                if select.select([0], [], [], 0.1)[0]:
                    streamed.extend(read(8192))
                publish('received', streamed)
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(shell, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable(variable, shell);

            using var tab = new TerminalTab("plain-paste", "Owned inert raw PTY", "", folder.FullName);
            var canvas = new TerminalCanvas { Session = tab };
            var window = new Window { Content = canvas, Width = 620, Height = 420 };
            try
            {
                window.Show();
                var pty = (Task<InteractivePtySession>)typeof(TerminalTab).GetField("_ptySession", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tab)!;
                Await(() => pty.IsCompletedSuccessfully && File.Exists(In("raw-ready")),
                    "an actual Linux kernel PTY reached noncanonical mode in its own inert child");
                Require(pty.Result.Kind == InteractiveTerminalKind.LinuxNativePty && canvas.Focus() && !tab.ScreenBuffer.BracketedPasteMode,
                    "the actual native kernel PTY is active and clipboard input is not bracketed");
                StartPlainClipboardPaste(window);
                Await(() => File.Exists(In("first-byte")), "the first byte physically arrived before Ctrl+C, not just in the clipboard queue");
                Require(!File.Exists(In("received")), "reading is held while the first physical write is in flight");
                Press(window, Key.Enter, RawInputModifiers.None, PhysicalKey.Enter);
                Press(window, Key.C, RawInputModifiers.Control, PhysicalKey.C);
                window.KeyTextInput("Z");
                window.KeyTextInput("Q");
                File.WriteAllText(In("release-reader"), "yes");
                Await(() => File.Exists(In("received")), "the same real PTY receives the admitted bytes, then Ctrl+C and fresh input");
                var bytes = File.ReadAllBytes(In("received"));
                var delivered = bytes.Count(value => value == (byte)'p');
                Require(delivered is > 0 and < 3 * frameLimit,
                    $"Ctrl+C drops the unadmitted remainder of the in-flight plain paste; receiver got {delivered} payload bytes");
                Require(bytes.Length == delivered + 3 && bytes.Take(delivered).All(b => b == (byte)'p') &&
                    bytes[^3] == 3 && bytes[^2] == (byte)'Z' && bytes[^1] == (byte)'Q',
                    "the old Enter and payload remainder are gone; no brackets leak and the fresh keys follow exactly one Ctrl+C");
            }
            finally
            {
                File.WriteAllText(In("release-reader"), "yes");
                window.Close();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
            folder.Delete(recursive: true);
        }

        CheckExactLogicalFrameBound();

        static void CheckExactLogicalFrameBound()
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            using var tab = new TerminalTab("held-plain-paste", "Owned inert frame sink", "");
            using var sink = new HeldPasteTransport();
            var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
                "offline-fixture", "/fixture", registered: true)!;
            var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
                [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
            using var session = (InteractivePtySession)ctor.Invoke([tab.Id, plan, sink, Array.Empty<byte>(), tab.ScreenBuffer]);
            typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));
            var canvas = new TerminalCanvas { Session = tab };
            var window = new Window { Content = canvas, Width = 620, Height = 420 };
            try
            {
                window.Show();
                Pump(80);
                Require(canvas.Focus() && !tab.ScreenBuffer.BracketedPasteMode, "the frame witness uses the nonbracketed native input path");
                StartPlainClipboardPaste(window);
                Await(() => sink.FirstPayload.Task.IsCompletedSuccessfully, "the first logical plain-paste frame is held in its own transport");
                Press(window, Key.C, RawInputModifiers.Control, PhysicalKey.C);
                window.KeyTextInput("Z");
                sink.Release.TrySetResult();
                Await(() => sink.Committed.EndsWith('Z'), "the same logical sink receives the interrupt and the later key");
                var text = sink.Committed;
                Require(sink.FirstPayload.Task.Result == frameLimit && text.Length == frameLimit + 2 &&
                    text[..frameLimit].All(c => c == 'p') && text.EndsWith("\x03Z", StringComparison.Ordinal),
                    "only the held logical 64 KiB frame survives, with no bracket frames or following payload");
            }
            finally
            {
                sink.Release.TrySetResult();
                window.Close();
            }
        }

        static void StartPlainClipboardPaste(Window window)
        {
            var clipboard = window.Clipboard!.SetTextAsync(new string('p', 3 * frameLimit));
            Await(() => clipboard.IsCompletedSuccessfully, "the actual clipboard contains the large plain paste");
            Press(window, Key.V, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.V);
        }

        static void Press(Window window, Key key, RawInputModifiers modifiers, PhysicalKey physical)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }

        static void Await(Func<bool> condition, string reason)
        {
            for (var i = 0; i < 400 && !condition(); i++) Pump(20);
            Require(condition(), reason);
        }
    }
}
