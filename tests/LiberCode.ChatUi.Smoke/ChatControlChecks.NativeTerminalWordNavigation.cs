using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTerminalWordNavigation()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-terminal-word-");
        using var tab = new TerminalTab("word-fixture", "Word navigation", "");
        // A raw byte sink, never a shell. The trailing marker delimits exactly what
        // arrived between key presses, including any duplicate or extra escape bytes.
        var start = new ProcessStartInfo("/usr/bin/python3") { WorkingDirectory = root.FullName };
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add("-u");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("""
            import sys, tty
            if sys.stdin.isatty(): tty.setraw(sys.stdin.fileno())
            frame = bytearray()
            print('READY', end='\r\n')
            while b := sys.stdin.buffer.read(1):
                if b == b'!':
                    print('HEX=' + frame.hex(), end='\r\n')
                    frame.clear()
                else:
                    frame.extend(b)
            """);
        using var session = new InteractivePtySession(tab.Id, root.FullName, start, buffer: tab.ScreenBuffer);
        typeof(TerminalTab).GetField("_ptySession", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(tab, Task.FromResult(session));
        var canvas = new TerminalCanvas { Session = tab };
        var window = new Window { Width = 640, Height = 420, Content = canvas };
        var row = 0;
        window.Show();
        try
        {
            canvas.Focus();
            Require(canvas.IsFocused && Read("READY"), "the focused native terminal has a ready, inert PTY receiver");
            foreach (var application in new[] { false, true })
            {
                tab.ScreenBuffer.FeedText(application ? "\u001b[?1h" : "\u001b[?1l");
                Require(tab.ScreenBuffer.ApplicationCursorKeys == application, "the actual DECCKM mode is active");
                var ordinary = application ? "1b4f441b4f43" : "1b5b441b5b43";
                Require(Pair(RawInputModifiers.None, ordinary), "plain arrows retain their cursor mode");
                Require(Pair(RawInputModifiers.Alt, "1b621b66"),
                    "Alt+Left and Alt+Right send exactly ESC b and ESC f to the native PTY");
                Require(Pair(RawInputModifiers.Control, "1b5b313b35441b5b313b3543"),
                    "Ctrl arrows retain the xterm modifier in both cursor modes");
                foreach (var extra in new[] { RawInputModifiers.Shift, RawInputModifiers.Control, RawInputModifiers.Meta })
                    Require(Pair(RawInputModifiers.Alt | extra, ordinary),
                        "mixed modifiers, including AltGr, never become word motions");
            }
            Console.WriteLine("Native terminal: exact Alt word motions and unchanged mixed, ordinary and Ctrl arrows in both cursor modes.");
        }
        finally
        {
            window.Close();
            session.Dispose();
            root.Delete(recursive: true);
        }

        bool Pair(RawInputModifiers modifiers, string hex)
        {
            window.KeyPress(Key.Left, modifiers, PhysicalKey.ArrowLeft, null);
            window.KeyRelease(Key.Left, modifiers, PhysicalKey.ArrowLeft, null);
            window.KeyPress(Key.Right, modifiers, PhysicalKey.ArrowRight, null);
            window.KeyRelease(Key.Right, modifiers, PhysicalKey.ArrowRight, null);
            window.KeyTextInput("!");
            return Read("HEX=" + hex);
        }

        bool Read(string expected)
        {
            var timer = Stopwatch.StartNew();
            var index = row++;
            string Line() => tab.ScreenBuffer.ExtractText(index, 0, index, 48, 0).Trim();
            while (Line().Length < expected.Length && timer.Elapsed < TimeSpan.FromSeconds(2)) Pump(10);
            return Line() == expected;
        }
    }
}
