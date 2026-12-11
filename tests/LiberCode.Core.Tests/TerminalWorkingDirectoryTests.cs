using System.Diagnostics;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

[CollectionDefinition("Temporary terminal environment", DisableParallelization = true)]
public sealed class TemporaryTerminalEnvironment { }

[Collection("Temporary terminal environment")]
public sealed class TerminalWorkingDirectoryTests
{
    [Fact]
    public async Task LinuxPtyStartsConfiguredShellWhosePathContainsSpaces()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/script") || !File.Exists("/bin/sh")) return;
        var root = Directory.CreateTempSubdirectory("libercode-shell-path-");
        var oldHome = Environment.GetEnvironmentVariable("HOME");
        var oldShell = Environment.GetEnvironmentVariable("SHELL");
        try
        {
            var shell = Path.Combine(root.FullName, "fixture shell with spaces");
            var marker = Path.Combine(root.FullName, "native-start.txt");
            await File.WriteAllTextAsync(shell, """
                #!/bin/sh
                if [ "$1" = "-c" ]; then exec /bin/sh -c "$2"; fi
                printf '%s\n%s\n' "$1" "$SHELL" > native-start.txt
                """);
            File.SetUnixFileMode(shell, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("HOME", root.FullName);
            Environment.SetEnvironmentVariable("SHELL", shell);
            using var terminal = new InteractivePtySession("shell-path-fixture", root.FullName);
            _ = await terminal.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(File.Exists(marker), "Linux PTY starts the exact configured shell even when its path contains spaces.");
            Assert.Equal(new[] { "-l", shell }, await File.ReadAllLinesAsync(marker));
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", oldHome);
            Environment.SetEnvironmentVariable("SHELL", oldShell);
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LinuxPtyPrefersAnExplicitUsableShellOverTheAmbientDefault(bool usable)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/script") || !File.Exists("/bin/sh")) return;
        var root = Directory.CreateTempSubdirectory("libercode-terminal-explicit-shell-");
        const string key = "LIBERCODE_TERMINAL_SHELL";
        var oldOverride = Environment.GetEnvironmentVariable(key);
        var oldHome = Environment.GetEnvironmentVariable("HOME");
        var oldShell = Environment.GetEnvironmentVariable("SHELL");
        try
        {
            var preferred = Path.Combine(root.FullName, "preferred fixture shell");
            var ambient = Path.Combine(root.FullName, "ambient fixture shell");
            foreach (var executable in new[] { preferred, ambient })
            {
                await File.WriteAllTextAsync(executable, """
                    #!/bin/sh
                    printf '%s\n%s\n' "$SHELL" "$1" > selected-shell.txt
                    """);
                File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    (executable == ambient || usable ? UnixFileMode.UserExecute : 0));
            }
            Environment.SetEnvironmentVariable("HOME", root.FullName);
            Environment.SetEnvironmentVariable("SHELL", ambient);
            Environment.SetEnvironmentVariable(key, "  " + preferred + "  ");
            using var terminal = new InteractivePtySession("terminal-shell-preference", root.FullName);
            _ = await terminal.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            var selected = await File.ReadAllLinesAsync(Path.Combine(root.FullName, "selected-shell.txt"));
            Assert.True(selected.SequenceEqual(new[] { usable ? preferred : ambient, "-l" }),
                "A usable explicit terminal executable wins over the ambient shell, with surrounding whitespace trimmed.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, oldOverride);
            Environment.SetEnvironmentVariable("HOME", oldHome);
            Environment.SetEnvironmentVariable("SHELL", oldShell);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void MacBrokerLaunchPlanUsesTheExplicitExecutableAndRetainsAmbientFallback()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-mac-shell-plan-");
        const string key = "LIBERCODE_TERMINAL_SHELL";
        var previousOverride = Environment.GetEnvironmentVariable(key);
        var previousShell = Environment.GetEnvironmentVariable("SHELL");
        try
        {
            var ambient = Path.Combine(root.FullName, "ambient shell");
            var explicitZsh = Path.Combine(root.CreateSubdirectory("shell folder").FullName, "zsh");
            foreach (var path in new[] { ambient, explicitZsh })
            {
                File.WriteAllText(path, "fixture never executed");
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            Environment.SetEnvironmentVariable("SHELL", ambient);
            Environment.SetEnvironmentVariable(key, "  " + explicitZsh + "  ");
            var start = MacPtyTransport.CreateLoginStartInfo(root.FullName);
            Assert.True(explicitZsh == start.FileName, "The Mac broker launch plan honors the valid explicit terminal shell.");
            Assert.Equal(root.FullName, start.WorkingDirectory);
            Assert.Equal(new[] { "-l", "+o", "prompt_sp" }, start.ArgumentList.ToArray());
            Assert.Equal(explicitZsh, start.Environment["SHELL"]);

            File.SetUnixFileMode(explicitZsh, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var fallback = MacPtyTransport.CreateLoginStartInfo(root.FullName);
            Assert.Equal(ambient, fallback.FileName);
            Assert.Equal("-l", Assert.Single(fallback.ArgumentList));
            Assert.Equal(ambient, fallback.Environment["SHELL"]);
            Assert.Equal(ambient, Environment.GetEnvironmentVariable("SHELL"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, previousOverride);
            Environment.SetEnvironmentVariable("SHELL", previousShell);
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("custom login wrapper", "0", "")]
    [InlineData("bash", "1", "-l")]
    [InlineData("zsh", "3", "-l|+o|prompt_sp")]
    public async Task MacExplicitTerminalWrapperStartsWithoutArgumentsAndKnownShellsKeepTheirOptions(
        string name, string expectedCount, string expectedArguments)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-mac-explicit-argv-");
        const string key = "LIBERCODE_TERMINAL_SHELL";
        var previousOverride = Environment.GetEnvironmentVariable(key);
        try
        {
            var path = Path.Combine(root.FullName, name);
            await ExecutableFixture.WriteAsync(path, """
                #!/bin/sh
                sep=
                joined=
                for argument do
                  joined="$joined$sep$argument"
                  sep='|'
                done
                [ "$#" = "$FIXTURE_ARG_COUNT" ] && [ "$joined" = "$FIXTURE_ARGUMENTS" ] || exit 42
                [ "$SHELL" = "$0" ] || exit 43
                printf '%s\n' 'fixture started'
                """);
            Environment.SetEnvironmentVariable(key, " " + path + " ");
            var start = MacPtyTransport.CreateLoginStartInfo(root.FullName);
            start.UseShellExecute = false;
            start.RedirectStandardOutput = true;
            Assert.Equal(path, start.FileName); // Never launch a real fallback or user profile in this fixture.
            start.Environment["FIXTURE_ARG_COUNT"] = expectedCount;
            start.Environment["FIXTURE_ARGUMENTS"] = expectedArguments;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var child = await ExecutableFixture.RunAsync(() => Task.FromResult(Process.Start(start)!));
            var output = await child.StandardOutput.ReadToEndAsync(deadline.Token);
            await child.WaitForExitAsync(deadline.Token);
            Assert.True(child.ExitCode == 0, "An explicit macOS terminal wrapper must start without unsupported login arguments.");
            Assert.Equal("fixture started", output.Trim());
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, previousOverride);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task StandaloneLinuxTerminalDoesNotInheritAnotherMultiplexerSession()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/script") || !File.Exists("/bin/sh")) return;
        var root = Directory.CreateTempSubdirectory("libercode-terminal-multiplexer-");
        var shell = Path.Combine(root.FullName, "fixture-shell");
        var values = new Dictionary<string, string>
        {
            ["HOME"] = root.FullName,
            ["SHELL"] = shell,
            ["TMUX"] = "/fixture/tmux/socket,123,0",
            ["TMUX_PANE"] = "%3",
            ["ZELLIJ"] = "0",
            ["ZELLIJ_SESSION_NAME"] = "existing",
            ["ZELLIJ_CONFIG_DIR"] = "/fixture/keep-zellij-config",
            ["LC_FIXTURE_TERMINAL_KEEP"] = "keep",
        };
        var previous = values.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        try
        {
            await File.WriteAllTextAsync(shell, """
                #!/bin/sh
                printf '%s\n' "${TMUX-unset}" "${TMUX_PANE-unset}" "${ZELLIJ-unset}" "${ZELLIJ_SESSION_NAME-unset}" \
                    "$ZELLIJ_CONFIG_DIR" "$LC_FIXTURE_TERMINAL_KEEP" "$TERM" > fixture-environment.txt
                """);
            File.SetUnixFileMode(shell, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (var (name, value) in values) Environment.SetEnvironmentVariable(name, value);
            using var terminal = new InteractivePtySession("multiplexer-scope", root.FullName);
            _ = await terminal.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            var marker = Path.Combine(root.FullName, "fixture-environment.txt");
            Assert.True(File.Exists(marker), "the inert fixture reached the actual PTY shell");
            var child = await File.ReadAllLinesAsync(marker);
            Assert.True(child.SequenceEqual(new[]
                { "unset", "unset", "unset", "unset", "/fixture/keep-zellij-config", "keep", "xterm-256color" }),
                "A standalone terminal does not inherit another tmux or Zellij session.");
            Assert.Equal(values["TMUX"], Environment.GetEnvironmentVariable("TMUX"));
            Assert.Equal(values["ZELLIJ_SESSION_NAME"], Environment.GetEnvironmentVariable("ZELLIJ_SESSION_NAME"));
        }
        finally
        {
            foreach (var (name, value) in previous) Environment.SetEnvironmentVariable(name, value);
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("bash", "0")]
    [InlineData("zsh", "2|-o|nopromptsp")]
    public async Task LinuxPtyUsesTheSelectedShellsNativeStartupArguments(string executableName, string arguments)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/script") || !File.Exists("/bin/sh")) return;
        var root = Directory.CreateTempSubdirectory("libercode-terminal-args-");
        var home = Environment.GetEnvironmentVariable("HOME");
        var selected = Environment.GetEnvironmentVariable("SHELL");
        try
        {
            var shell = Path.Combine(root.FullName, executableName);
            var marker = Path.Combine(root.FullName, "terminal-args.txt");
            await File.WriteAllTextAsync(shell, """
                #!/bin/sh
                { printf '%s\n' "$SHELL" "$#"; for arg do printf '%s\n' "$arg"; done; } > terminal-args.txt
                """);
            File.SetUnixFileMode(shell, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("HOME", root.FullName);
            Environment.SetEnvironmentVariable("SHELL", shell);
            using var terminal = new InteractivePtySession("shell-arguments-fixture", root.FullName);
            _ = await terminal.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(File.Exists(marker), "the known-shell fixture starts on the actual Linux PTY");
            var lines = await File.ReadAllLinesAsync(marker);
            Assert.Equal(shell, lines[0]);
            Assert.True(lines.Skip(1).SequenceEqual(arguments.Split('|')),
                "Linux launches Bash without login arguments and Zsh with nopromptsp.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", home);
            Environment.SetEnvironmentVariable("SHELL", selected);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void InteractiveTerminalRejectsMissingCheckout()
    {
        // Old code reaches the system PTY utility. In the fixture its only
        // child is true, not an interactive user shell or profile.
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/script") || !File.Exists("/usr/bin/true")) return;
        var root = Directory.CreateTempSubdirectory("libercode-terminal-cwd-");
        var previousHome = Environment.GetEnvironmentVariable("HOME");
        var previousShell = Environment.GetEnvironmentVariable("SHELL");
        try
        {
            Environment.SetEnvironmentVariable("HOME", root.FullName);
            Environment.SetEnvironmentVariable("SHELL", "/usr/bin/true");
            var gone = Path.Combine(root.FullName, "missing-checkout");
            var failure = Record.Exception(() =>
            {
                using var terminal = new InteractivePtySession("missing-fixture", gone);
            });
            Assert.True(failure is TerminalLaunchException { InnerException: DirectoryNotFoundException },
                "A missing checkout must not start a shell in another directory.");
            Assert.False(Directory.Exists(gone));
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", previousHome);
            Environment.SetEnvironmentVariable("SHELL", previousShell);
            root.Delete(recursive: true);
        }
    }
}
