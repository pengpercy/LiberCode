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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnavailableDiagnosticDirectoryDoesNotBlockStartupOrLaterPrivateWrites(bool alreadyStarted)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "logs");
            var log = new LocalDiagnosticLog(path);
            if (alreadyStarted)
            {
                log.Write("process.start");
                Assert.Single(Directory.GetFiles(path, "*.log"));
                Directory.Delete(path, recursive: true);
            }

            File.WriteAllText(path, "leave blocker untouched");
            log.Write("startup.phase", new IOException("private-exception-fixture"), phase: "database-open");
            Assert.Equal(PreviousDesktopRun.None, log.ReadPreviousDesktopRun());
            Assert.Equal("leave blocker untouched", File.ReadAllText(path));

            File.Delete(path);
            log.Write("startup.phase", new IOException("private-recovered-fixture"), phase: "window-opened");
            var file = Assert.Single(Directory.GetFiles(path, "*.log"));
            var text = File.ReadAllText(file);
            Assert.Contains("startup.phase phase=window-opened exception=System.IO.IOException", text);
            Assert.DoesNotContain("phase=database-open", text);
            Assert.DoesNotContain("private-exception-fixture", text);
            Assert.DoesNotContain("private-recovered-fixture", text);
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(path));
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void RetentionKeepsWholeNewestRunsAndReservesBothCurrentSegments()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            // Six pairs and three single-run files force the cutoff inside a
            // pair if cleanup were to count individual files.
            const int completeRuns = 9;
            for (int i = 0; i < completeRuns; i++)
            {
                File.WriteAllText(Path.Combine(directory.FullName, RunName(i) + ".log"), "generated");
                if (i < 6)
                    File.WriteAllText(Path.Combine(directory.FullName, RunName(i) + ".older.log"), "generated");
            }

            var foreign = Path.Combine(directory.FullName, "libercode-keep-not-an-app-log.log");
            File.WriteAllText(foreign, "leave me alone");
            if (!OperatingSystem.IsWindows())
                File.CreateSymbolicLink(Path.Combine(directory.FullName, RunName(0) + ".shadow.log"), foreign);

            var log = new LocalDiagnosticLog(directory.FullName, maxBytes: 4096);
            for (int i = 0; i < 200; i++) log.Write("startup.fixture-breadcrumb", value: i);
            var generatedFiles = directory.GetFiles("*.log").Where(file => file.Name != Path.GetFileName(foreign) &&
                !file.Name.EndsWith(".shadow.log", StringComparison.Ordinal)).ToArray();
            Assert.Equal(13, generatedFiles.Length);
            for (int i = 0; i < completeRuns; i++)
            {
                Assert.Equal(i >= 2, File.Exists(Path.Combine(directory.FullName, RunName(i) + ".log")));
                Assert.Equal(i is >= 2 and < 6, File.Exists(Path.Combine(directory.FullName, RunName(i) + ".older.log")));
            }
            Assert.Equal("leave me alone", File.ReadAllText(foreign));
            if (!OperatingSystem.IsWindows())
                Assert.NotNull(new FileInfo(Path.Combine(directory.FullName, RunName(0) + ".shadow.log")).LinkTarget);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void RotationCapsAnOversizedRecordAndKeepsValidUtf8AndNewline()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            const int maxBytes = 4096;
            var log = new LocalDiagnosticLog(directory.FullName, maxBytes);
            log.Write("process.start");
            var type = typeof(string);
            for (int i = 0; i < 48; i++) type = typeof(异常信息很长的测试类型<>).MakeGenericType(type);
            var exception = (Exception)Activator.CreateInstance(type)!;
            log.Write("desktop.fatal", exception);
            var files = directory.GetFiles("*.log");
            Assert.Equal(2, files.Length);
            Assert.All(files, file => Assert.InRange(file.Length, 1, maxBytes));
            var current = Assert.Single(files, file => !file.Name.EndsWith(".older.log", StringComparison.Ordinal));
            var content = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(File.ReadAllBytes(current.FullName));
            Assert.Contains(" desktop.fatal exception=", content);
            Assert.EndsWith(" [truncated]\n", content, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static string RunName(int increment) =>
        FormattableString.Invariant($"libercode-20211201T0000{increment:00}0000000-42-00000000000000000000000000000001");

    public sealed class 异常信息很长的测试类型<T> : Exception;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ThrowFixtureFailure() => throw new InvalidOperationException("private-prompt-fixture /Users/private/settings");
}
