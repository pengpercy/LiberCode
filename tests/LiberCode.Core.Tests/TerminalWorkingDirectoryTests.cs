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
