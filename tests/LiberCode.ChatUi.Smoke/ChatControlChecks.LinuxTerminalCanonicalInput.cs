using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLinuxTerminalCanonicalLongInput()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/script") || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("This opt-in fixture requires util-linux script and Python 3.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string shellVariable = "LIBERCODE_TERMINAL_SHELL";
        var previous = Environment.GetEnvironmentVariable(shellVariable);
        var dir = Directory.CreateTempSubdirectory("libercode-linux-pty-mode-fixture-");
        try
        {
            var shell = Path.Combine(dir.FullName, "fixture-terminal-reader");
            File.WriteAllText(shell, """
                #!/usr/bin/python3
                import json, os, pathlib, select, termios, time, tty
                base = pathlib.Path('.')
                deadline = time.monotonic() + 25

                def save(name, value):
                    temp = base / (name + '.tmp')
                    temp.write_text(json.dumps(value), encoding='utf-8')
                    temp.replace(base / name)

                def read():
                    remaining = deadline - time.monotonic()
                    if remaining <= 0 or not select.select([0], [], [], remaining)[0]:
                        raise TimeoutError('fixture PTY input did not arrive')
                    data = os.read(0, 65536)
                    if not data:
                        raise EOFError('fixture PTY closed')
                    return data

                assert os.isatty(0), 'not a kernel TTY'
                attrs = termios.tcgetattr(0)
                attrs[0] = (attrs[0] | termios.ICRNL) & ~(termios.IGNCR | termios.INLCR)
                attrs[3] = (attrs[3] | termios.ICANON) & ~termios.ECHO
                termios.tcsetattr(0, termios.TCSANOW, attrs)
                assert termios.tcgetattr(0)[3] & termios.ICANON
                save('canonical-ready.json', True)
                canonical = []
                while True:
                    line = read().decode('ascii')
                    canonical.append(line)
                    if line == 'y\n':
                        break
                save('canonical-received.json', canonical)
                tty.setraw(0, termios.TCSANOW)
                assert not termios.tcgetattr(0)[3] & termios.ICANON
                save('raw-ready.json', True)
                remainder = b''
                raw = []
                while len(raw) < 2:
                    remainder += read()
                    while b'\r' in remainder:
                        line, remainder = remainder.split(b'\r', 1)
                        raw.append(line.decode('ascii'))
                save('raw-received.json', raw)
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(shell, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable(shellVariable, shell);

            using var tab = new TerminalTab("canonical-fixture", "Owned Linux PTY byte reader", "", dir.FullName);
            var canvas = new TerminalCanvas { Session = tab };
            var window = new Window { Width = 720, Height = 430, Content = canvas };
            try
            {
                window.Show();
                var startup = (Task)typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab)!;
                Await(() => startup.IsCompletedSuccessfully && File.Exists(In("canonical-ready.json")),
                    "the actual Linux PTY starts and the inert child confirms ICANON on the terminal");
                Require(canvas.Focus(), "the real terminal accepts native keyboard and clipboard input");
                var attachment = typeof(TerminalCanvas).GetField("_inputAttachment", hidden)!.GetValue(canvas)!;
                var tail = attachment.GetType().GetField("_tail", hidden)!;
                var first = new string('x', 5200);
                var second = new string('z', 5300);
                Paste(first + "\n");
                Paste(second + "\n");
                window.KeyTextInput("y");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Await(() => File.Exists(In("canonical-received.json")), "the short native key line reaches the actual canonical reader");
                var canonical = ReadLines("canonical-received.json");
                Await(() => File.Exists(In("raw-ready.json")), "the child independently confirms exit from actual kernel ICANON");
                Require(canonical.SequenceEqual(["y\n"]),
                    "no overlong native input enters the kernel before raw; actual canonical frame lengths=" +
                    string.Join(",", canonical.Select(line => line.TrimEnd('\n').Length)));
                Await(() => File.Exists(In("raw-received.json")), "the two held long inputs reach the same now-raw TTY");
                Require(ReadLines("raw-received.json").SequenceEqual([first, second]),
                    "kernel raw startup release keeps all bytes of both pastes and preserves FIFO after the short line");

                void Paste(string text)
                {
                    var set = window.Clipboard!.SetTextAsync(text);
                    Await(() => set.IsCompletedSuccessfully, "fixture clipboard was set");
                    var prior = (Task)tail.GetValue(attachment)!;
                    const RawInputModifiers mod = RawInputModifiers.Control | RawInputModifiers.Shift;
                    window.KeyPress(Key.V, mod, PhysicalKey.V, null);
                    window.KeyRelease(Key.V, mod, PhysicalKey.V, null);
                    Await(() => tail.GetValue(attachment) is Task current && !ReferenceEquals(current, prior) && current.IsCompletedSuccessfully,
                        "the real native paste releases clipboard admission without waiting for the next shell mode");
                }
                string In(string name) => Path.Combine(dir.FullName, name);
                string[] ReadLines(string name) => JsonSerializer.Deserialize<string[]>(File.ReadAllText(In(name)))!;
            }
            finally { window.Close(); }
        }
        finally
        {
            Environment.SetEnvironmentVariable(shellVariable, previous);
            dir.Delete(recursive: true);
        }

        static void Await(Func<bool> ready, string message)
        {
            for (var i = 0; i < 400 && !ready(); i++) Pump(20);
            Require(ready(), message);
        }
    }
}
