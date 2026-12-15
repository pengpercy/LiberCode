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
    internal static void TerminalControlNul()
    {
        if (!OperatingSystem.IsLinux()) return;
        var fixture = Directory.CreateTempSubdirectory("libercode-terminal-control-bytes-");
        using var tab = new TerminalTab("control-byte-fixture", "Disposable bytes", "");
        using var session = AttachControlByteReader(tab, fixture);
        var canvas = new TerminalCanvas { Session = tab };
        var window = new Window { Width = 620, Height = 420, Content = canvas };
        window.Show();
        try
        {
            canvas.Focus();
            Pump(80);
            Press(Key.A, PhysicalKey.A, "a", RawInputModifiers.Control);
            Require(ReadByte(0, 1), "the focused terminal sends Ctrl+A to an inert local byte reader");
            Press(Key.Space, PhysicalKey.Space, " ", RawInputModifiers.Control);
            Require(ReadByte(1, 0), "Ctrl+Space sends one NUL byte to the actual native terminal stream.");
            Press(Key.D2, PhysicalKey.Digit2, "@", RawInputModifiers.Control | RawInputModifiers.Shift);
            Require(ReadByte(2, 0), "the layout-provided Ctrl+@ sends a second NUL, not a literal at sign");
            Press(Key.D2, PhysicalKey.Digit2, "@", RawInputModifiers.Control);
            Require(ReadByte(3, 0), "an at sign that needs no Shift on the active layout also sends NUL");
            Press(Key.D2, PhysicalKey.Digit2, "2", RawInputModifiers.Control | RawInputModifiers.Shift);
            Press(Key.D2, PhysicalKey.Digit2, "@", RawInputModifiers.Alt | RawInputModifiers.Control);
            window.KeyTextInput("@");
            Require(ReadByte(4, 64), "AltGr is not consumed as a control chord, and plain text remains literal");
            Press(Key.Tab, PhysicalKey.Tab, "\t", RawInputModifiers.None);
            Require(ReadByte(5, 9), "ordinary terminal navigation still emits its own byte");
        }
        finally
        {
            window.Close();
            session.Dispose();
            fixture.Delete(recursive: true);
        }

        void Press(Key key, PhysicalKey physical, string text, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physical, text);
            window.KeyRelease(key, modifiers, physical, text);
        }

        bool ReadByte(int row, int value) => ReadControlByte(tab, row, value);
    }

    private static InteractivePtySession AttachControlByteReader(TerminalTab tab, DirectoryInfo fixture)
    {
        var start = new ProcessStartInfo("/usr/bin/python3") { WorkingDirectory = fixture.FullName };
        start.Environment.Clear();
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add("-u");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("import sys\nwhile chunk := sys.stdin.buffer.read(1):\n print('BYTE=' + str(chunk[0]), end=chr(13) + chr(10), flush=True)");
        var session = new InteractivePtySession(tab.Id, fixture.FullName, start, buffer: tab.ScreenBuffer);
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));
        return session;
    }

    private static bool ReadControlByte(TerminalTab tab, int row, int value)
    {
        var stopwatch = Stopwatch.StartNew();
        var expected = "BYTE=" + value;
        bool Present() => tab.ScreenBuffer.ExtractText(row, 0, row, 35, 0).Trim() == expected;
        while (!Present() && stopwatch.Elapsed < TimeSpan.FromSeconds(2)) Pump(10);
        return Present();
    }
}
