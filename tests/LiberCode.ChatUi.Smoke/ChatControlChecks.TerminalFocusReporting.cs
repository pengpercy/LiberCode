using System.Reflection;
using System.Text;
using Avalonia.Controls;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTerminalFocusReporting()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("This fixture requires a local Linux PTY and Python 3.");
        const string shellVariable = "LIBERCODE_TERMINAL_SHELL";
        var previousShell = Environment.GetEnvironmentVariable(shellVariable);
        var scratch = Directory.CreateTempSubdirectory("libercode-focus-reporting-");
        try
        {
            var executable = At("inert-focus-reader");
            File.WriteAllText(executable, """
                #!/usr/bin/python3
                import os, pathlib, select, termios, time, tty
                base = pathlib.Path('.')
                deadline = time.monotonic() + 20
                assert os.isatty(0)
                tty.setraw(0, termios.TCSANOW)
                def publish(name, data):
                    pending = base / (name + '.tmp')
                    pending.write_bytes(data)
                    pending.replace(base / name)
                def wait_until(name):
                    while not (base / name).exists():
                        if time.monotonic() > deadline: raise TimeoutError(name)
                        time.sleep(.01)
                def through(delimiter):
                    output = b''
                    while delimiter not in output:
                        remaining = deadline - time.monotonic()
                        if remaining <= 0 or not select.select([0], [], [], remaining)[0]:
                            raise TimeoutError('input delimiter')
                        chunk = os.read(0, 256)
                        if not chunk: raise EOFError('PTY')
                        output += chunk
                    assert output.endswith(delimiter)
                    return output[:-len(delimiter)]
                os.write(1, b'focus fixture ready\r\n')
                wait_until('enable')
                os.write(1, b'\x1b[?1004hdec focus enabled\r\n')
                publish('enabled', through(b'e'))
                os.write(1, b'\x1b[?1004ldec focus disabled\r\n')
                publish('disabled', through(b'd'))
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable(shellVariable, executable);
            using var tab = new TerminalTab("focus-reporting-fixture", "Inert kernel PTY focus reader", "", scratch.FullName);
            var canvas = new TerminalCanvas { Session = tab };
            var other = new Button { Content = "Outside terminal" };
            var view = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
            view.Children.Add(other);
            Grid.SetRow(canvas, 1);
            view.Children.Add(canvas);
            var window = new Window { Width = 735, Height = 425, Content = view };
            window.Show();
            try
            {
                var startup = (Task)typeof(TerminalTab).GetField("_ptySession", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(tab)!;
                Wait(() => startup.IsCompletedSuccessfully && Shows("focus fixture ready"),
                    "the real native kernel PTY is attached and its inert raw reader is ready");
                Require(other.Focus() && other.IsFocused, "keyboard focus starts outside the native terminal");
                File.WriteAllText(At("enable"), "");
                Wait(() => Shows("dec focus enabled"), "the real terminal screen consumed DECSET 1004 before focus moved");
                FocusRound();
                tab.SendText("e");
                Wait(() => File.Exists(At("enabled")) && Shows("dec focus disabled"),
                    "the first raw capture completed and the native terminal consumed DECRST 1004");
                FocusRound();
                tab.SendText("d");
                Wait(() => File.Exists(At("disabled")), "the disabled raw capture completed");

                var enabled = File.ReadAllBytes(At("enabled"));
                Require(enabled.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes("\x1b[I\x1b[O")),
                    "the negotiated terminal emits exactly one DEC focus-in and one focus-out across native focus transitions");
                Require(File.ReadAllBytes(At("disabled")).Length == 0,
                    "the same native focus transitions emit no terminal input after resetting DEC 1004");
            }
            finally { window.Close(); }

            bool Shows(string marker) => tab.ScreenBuffer.GetSnapshot(0).Lines.Any(line =>
                new string(line.Select(cell => cell.Char).ToArray()).Contains(marker, StringComparison.Ordinal));

            void FocusRound()
            {
                Require(canvas.Focus() && canvas.IsFocused, "the actual terminal canvas owns keyboard focus");
                canvas.Focus();
                Require(other.Focus() && other.IsFocused && !canvas.IsFocused, "the outside native button owns keyboard focus");
                other.Focus();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(shellVariable, previousShell);
            scratch.Delete(recursive: true);
        }

        string At(string name) => Path.Combine(scratch.FullName, name);

        static void Wait(Func<bool> condition, string message)
        {
            for (var i = 0; i < 300 && !condition(); i++) Pump(12);
            Require(condition(), message);
        }
    }
}
