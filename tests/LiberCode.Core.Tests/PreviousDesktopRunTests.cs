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

    [Theory]
    [InlineData("desktop.returned value=0 value=9")]
    [InlineData("desktop.returned value=+0")]
    [InlineData("desktop.returned phase= value=0")]
    [InlineData("desktop.returned value=0 extra=metadata")]
    [InlineData("process.exit value=2147483648")]
    [InlineData("process.unhandled value=1 value=0")]
    [InlineData("desktop.fatal unstructured-data")]
    [InlineData("desktop.fatal exception=\tprivate")]
    public void MalformedLifecycleRecordsDoNotClaimNormalOrFailedExit(string malformed)
    {
        Write(Name(1), "process.start", malformed);
        Assert.Equal(PreviousDesktopRun.Unclassified, MakeLog().ReadPreviousDesktopRun());
    }

    [Theory]
    [InlineData("desktop.returned value=0")]
    [InlineData("desktop.fatal exception=System.Exception")]
    [InlineData("process.secondary-instance")]
    public void CorruptCompanionSegmentOverridesPartialPositiveEvidence(string marker)
    {
        Write(Name(1), "process.start", "desktop.returned value=0");
        Write(Name(2) + ".older", "process.start", marker);
        File.WriteAllBytes(Path.Combine(_directory.FullName, Name(2) + ".log"), [0xff, 0xfe, 0x0a]);
        Assert.Equal(PreviousDesktopRun.Unclassified, MakeLog().ReadPreviousDesktopRun());
    }

    [Theory]
    [InlineData("desktop.returned value=0", PreviousDesktopRun.NormalExit)]
    [InlineData("desktop.fatal exception=System.Exception", PreviousDesktopRun.FailureRecorded)]
    [InlineData("process.secondary-instance", PreviousDesktopRun.NormalExit)]
    public void InterruptedRotationNeverTrustsAnOrphanedOlderSegment(string marker, PreviousDesktopRun complete)
    {
        Write(Name(1), "process.start", "desktop.returned value=0");
        Write(Name(2) + ".older", "process.start", marker);

        Assert.Equal(PreviousDesktopRun.Unclassified, MakeLog().ReadPreviousDesktopRun());

        Write(Name(2), "process.exit value=0");
        Assert.Equal(complete, MakeLog().ReadPreviousDesktopRun());
    }

    [Fact]
    public void ALinkedCurrentSegmentCannotCompleteARotationPair()
    {
        if (OperatingSystem.IsWindows()) return;
        Write(Name(1), "process.start", "desktop.returned value=0");
        Write(Name(2) + ".older", "process.start", "desktop.returned value=0");
        var target = Path.Combine(_directory.FullName, "outside-app-log.txt");
        File.WriteAllText(target, Stamp + " process.exit value=77\n");
        File.CreateSymbolicLink(Path.Combine(_directory.FullName, Name(2) + ".log"), target);

        Assert.Equal(PreviousDesktopRun.Unclassified, MakeLog().ReadPreviousDesktopRun());
    }

    [Fact]
    public void RejectsALongSingleRecordEvenWhenTheSegmentFitsItsAllowance()
    {
        Write(Name(1), "process.start", "desktop.returned value=0", "startup.phase phase=" + new string('x', 512 * 1024));
        Assert.Equal(PreviousDesktopRun.Unclassified, MakeLog().ReadPreviousDesktopRun());
    }

    [Fact]
    public void ValidFatalMarkerFromTheWriterAndNonfatalUnhandledRemainDistinguishable()
    {
        var previous = MakeLog();
        previous.Write("process.start", phase: "entry");
        previous.Write("process.unhandled", new InvalidOperationException("opaque"), value: 0, phase: "entry");
        Assert.Equal(PreviousDesktopRun.ClosureNotRecorded, MakeLog().ReadPreviousDesktopRun());

        previous.Write("desktop.fatal", new InvalidOperationException("opaque"), phase: "avalonia-runtime");
        Assert.Equal(PreviousDesktopRun.FailureRecorded, MakeLog().ReadPreviousDesktopRun());
    }

    private LocalDiagnosticLog MakeLog() => new(_directory.FullName);

    private void Write(string name, params string[] events) =>
        File.WriteAllText(Path.Combine(_directory.FullName, name + ".log"),
            string.Concat(events.Select(code => Stamp + " " + code + "\n")));

    public void Dispose() => _directory.Delete(recursive: true);
}
