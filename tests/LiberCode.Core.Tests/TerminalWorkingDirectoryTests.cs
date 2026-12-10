using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

[CollectionDefinition("Temporary terminal environment", DisableParallelization = true)]
public sealed class TemporaryTerminalEnvironment { }

[Collection("Temporary terminal environment")]
public sealed class TerminalWorkingDirectoryTests
{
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
