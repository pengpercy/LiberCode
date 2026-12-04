using LiberCode.Core.Diagnostics;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalDiagnosticLogTests
{
    [Fact]
    public void FailureLogKeepsSeverityContextAndFramesButNotMessagesPathsOrData()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new LocalDiagnosticLog(directory.FullName);
            log.Write("startup.phase", phase: "database-open");
            try { ThrowFixtureFailure(); }
            catch (InvalidOperationException exception)
            {
                exception.Data["token"] = "private-token-fixture";
                log.Write("desktop.fatal", exception, value: 1, phase: "database-open");
            }

            var file = Assert.Single(directory.GetFiles("*.log"));
            var text = File.ReadAllText(file.FullName);
            Assert.Contains("startup.phase phase=database-open", text);
            Assert.Contains("desktop.fatal phase=database-open value=1 exception=System.InvalidOperationException", text);
            Assert.Contains(nameof(ThrowFixtureFailure), text);
            Assert.DoesNotContain("/Users/private", text);
            Assert.DoesNotContain("private-token-fixture", text);
            Assert.DoesNotContain("private-prompt-fixture", text);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file.FullName));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void LogRotatesAndAnUnwritableSinkDoesNotThrow()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new LocalDiagnosticLog(directory.FullName, maxBytes: 4096);
            for (var i = 0; i < 200; i++) log.Write("startup.fixture-breadcrumb", value: i);
            log.Write("process.exit", value: 1);
            Assert.Equal(2, directory.GetFiles("*.log").Length);
            var current = Assert.Single(directory.GetFiles("*.log"), file => !file.Name.EndsWith(".older.log"));
            Assert.Contains("process.exit value=1", File.ReadAllText(current.FullName));
            var unavailable = Path.Combine(directory.FullName, "not-a-directory");
            File.WriteAllText(unavailable, "");
            new LocalDiagnosticLog(unavailable).Write("startup.phase");
        }
        finally { directory.Delete(recursive: true); }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ThrowFixtureFailure() => throw new InvalidOperationException("private-prompt-fixture /Users/private/settings");
}
