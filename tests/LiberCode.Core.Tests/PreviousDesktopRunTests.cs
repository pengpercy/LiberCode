using LiberCode.Core.Diagnostics;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PreviousDesktopRunTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-previous-run-");
    private static string Name(int increment) => $"libercode-20211201T0000{increment:00}0000000-42-00000000000000000000000000000001";
    private const string Stamp = "2021-12-01T00:00:00.0000000+08:00";

    [Theory]
    [InlineData("desktop.returned value=0", PreviousDesktopRun.NormalExit)]
    [InlineData("desktop.returned phase=avalonia-runtime value=0", PreviousDesktopRun.NormalExit)]
    [InlineData("desktop.returned value=1", PreviousDesktopRun.FailureRecorded)]
    [InlineData("process.exit value=2", PreviousDesktopRun.FailureRecorded)]
    [InlineData("process.unhandled phase=entry value=1 exception=System.Exception", PreviousDesktopRun.FailureRecorded)]
    [InlineData("process.exit value=0", PreviousDesktopRun.Unclassified)]
    [InlineData("desktop.cleanup.complete", PreviousDesktopRun.Unclassified)]
    [InlineData("startup.phase phase=database-open", PreviousDesktopRun.ClosureNotRecorded)]
    [InlineData("startup.phase phase=desktop.returned value=0", PreviousDesktopRun.ClosureNotRecorded)]
    [InlineData("desktop.exit.requested value=0", PreviousDesktopRun.ClosureNotRecorded)]
    public void ClassifiesOnlyObservedLifecycleEvidence(string lastEvent, PreviousDesktopRun expected)
    {
        Write(Name(1), "process.start", lastEvent);
        Assert.Equal(expected, MakeLog().ReadPreviousDesktopRun());
    }

    [Fact]
    public void ReadsRotatedEvidenceSkipsSecondaryAndCurrentRunsAndIgnoresForeignFiles()
    {
        Write(Name(1) + ".older", "process.start", "desktop.returned value=0");
        Write(Name(1), "process.exit value=0");
        Write(Name(2), "process.start", "process.secondary-instance", "process.exit value=0");
        Write("libercode-20991201T0000000000000-42-00000000000000000000000000000001", "process.start");
        Write("libercode-unrelated-user-data", "process.start", "desktop.fatal");
        Write("libercode-20221201T0000000000000-42-not-a-guid", "process.start", "desktop.fatal");

        var current = MakeLog();
        current.Write("process.start");
        current.Write("desktop.fatal");
        Assert.Equal(PreviousDesktopRun.NormalExit, current.ReadPreviousDesktopRun());
    }

    [Fact]
    public void ExplicitFailureOverridesAnEarlierNormalReturnAndTruncatedEventsAreNotTrusted()
    {
        Write(Name(1), "process.start", "desktop.returned value=0", "process.exit value=5");
        Assert.Equal(PreviousDesktopRun.FailureRecorded, MakeLog().ReadPreviousDesktopRun());

        Write(Name(2), "process.start");
        File.AppendAllText(Path.Combine(_directory.FullName, Name(2) + ".log"), Stamp + " desktop.returned value=0");
        Assert.Equal(PreviousDesktopRun.Unclassified, MakeLog().ReadPreviousDesktopRun());
    }

    [Fact]
    public void OversizedFilesAreUnclassifiedAndForeignFilesAreNotPruned()
    {
        Write("libercode-unrelated-user-data", "process.start", "desktop.fatal");
        for (int i = 0; i < 20; i++) Write(Name(i), "process.start");
        File.AppendAllText(Path.Combine(_directory.FullName, Name(19) + ".log"), new string('x', 600_000));
        var current = MakeLog();

        Assert.Equal(PreviousDesktopRun.Unclassified, current.ReadPreviousDesktopRun());
        current.Write("process.start");
        Assert.True(File.Exists(Path.Combine(_directory.FullName, "libercode-unrelated-user-data.log")));
    }

    [Fact]
    public void DoesNotFollowSymlinkedAppLogNames()
    {
        if (OperatingSystem.IsWindows()) return; // Creation can require Developer Mode.
        Write(Name(1), "process.start", "desktop.returned value=0");
        var target = Path.Combine(_directory.FullName, "outside-app-log.txt");
        File.WriteAllText(target, Stamp + " desktop.fatal\n");
        File.CreateSymbolicLink(Path.Combine(_directory.FullName, Name(2) + ".log"), target);
        Assert.Equal(PreviousDesktopRun.NormalExit, MakeLog().ReadPreviousDesktopRun());
    }

    private LocalDiagnosticLog MakeLog() => new(_directory.FullName);

    private void Write(string name, params string[] events) =>
        File.WriteAllText(Path.Combine(_directory.FullName, name + ".log"),
            string.Concat(events.Select(code => Stamp + " " + code + "\n")));

    public void Dispose() => _directory.Delete(recursive: true);
}
