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
    internal static void TerminalPasteOrder()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-terminal-order-");
        using var tab = new TerminalTab("ordered-byte-fixture", "Disposable order", "");
        var start = new ProcessStartInfo("/usr/bin/python3") { WorkingDirectory = root.FullName };
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add("-u");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("import sys, tty\nif sys.stdin.isatty(): tty.setraw(sys.stdin.fileno())\nprint('READY', end=chr(13)+chr(10))\nwhile chunk := sys.stdin.buffer.read(1):\n print('BYTE=' + str(chunk[0]), end=chr(13)+chr(10), flush=True)");
        using var session = new InteractivePtySession(tab.Id, root.FullName, start, buffer: tab.ScreenBuffer);
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));
        var canvas = new TerminalCanvas { Session = tab };
        Window window = new() { Width = 640, Height = 420, Content = canvas };
        window.Show();
        try
        {
            canvas.Focus();
            Require(Read(0, "READY"), "the inert local byte sink is ready");
            var held = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = Paste(() => held.Task);
            var second = Paste(() => Task.FromResult<string?>("B"));
            window.KeyTextInput("k");
            held.TrySetResult("A");
            Require(Read(1, "BYTE=65") && Read(2, "BYTE=66") && Read(3, "BYTE=107"),
                "The native terminal sends the deferred clipboard writes before the later keystroke.");
            Require(first.IsCompletedSuccessfully && second.IsCompletedSuccessfully, "both clipboard requests have settled");

            var interrupted = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Paste(() => interrupted.Task);
            window.KeyTextInput("q");
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            window.KeyTextInput("Z");
            interrupted.TrySetResult("X");
            Require(Read(4, "BYTE=3") && Read(5, "BYTE=90"),
                "Ctrl+C is delivered immediately and fresh typing is not held with cancelled input");
            Pump(100);
            Require(tab.ScreenBuffer.ExtractText(6, 0, 6, 31, 0).Trim().Length == 0,
                "the cancelled clipboard text and queued pre-interrupt key never reach the terminal");

            var staleClipboard = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Paste(() => staleClipboard.Task);
            window.KeyTextInput("q");
            canvas.Session = null;
            canvas.Session = tab;
            canvas.Focus();
            window.KeyTextInput("Y");
            staleClipboard.TrySetResult("W");
            Require(Read(6, "BYTE=89"), "a new attachment may type without waiting on the detached queue");
            Pump(100);
            Require(tab.ScreenBuffer.ExtractText(7, 0, 7, 31, 0).Trim().Length == 0,
                "queued input cannot resume after its old attachment was revoked");
        }
        finally
        {
            window.Close();
            session.Dispose();
            root.Delete(recursive: true);
        }

        Task Paste(Func<Task<string?>> read) =>
            (Task)typeof(TerminalCanvas).GetMethod("PasteFromAsync", hidden)!.Invoke(canvas, [read])!;

        bool Read(int row, string expected)
        {
            var watch = Stopwatch.StartNew();
            bool Present() => tab.ScreenBuffer.ExtractText(row, 0, row, 31, 0).Trim() == expected;
            while (!Present() && watch.Elapsed < TimeSpan.FromSeconds(2)) Pump(10);
            return Present();
        }
    }
}
