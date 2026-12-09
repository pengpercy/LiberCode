using LiberCode.Core.Diagnostics;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3DiagnosticRotationRecoveryTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-rotation-fixture-");
    private const string Stamp = "2026-12-04T20:51:34.7591040+08:00 ";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LiveWriterRecoversStagedRecordWithOrWithoutActiveAndHistory(bool hasActiveAndHistory)
    {
        var logger = NewWriter(out var current, out var older, out var staged);
        if (hasActiveAndHistory)
            File.WriteAllText(older, Line("fixture.history-before-limit"));
        else
            File.Delete(current);
        File.WriteAllText(staged, Line("fixture.rotation-staged"));

        logger.Write("fixture.next", new IOException("private-fixture-value"));

        Assert.False(File.Exists(staged));
        var activeText = File.ReadAllText(current);
        Assert.StartsWith(Line("fixture.rotation-staged"), activeText, StringComparison.Ordinal);
        Assert.Contains(" fixture.next exception=System.IO.IOException", activeText);
        Assert.DoesNotContain("private-fixture-value", activeText);
        Assert.Equal(hasActiveAndHistory, File.Exists(older));
        if (hasActiveAndHistory)
            Assert.EndsWith(" process.start\n", File.ReadAllText(older), StringComparison.Ordinal);
        Assert.True(_directory.GetFiles("*.log").Length <= 2);
    }

    [Theory]
    [InlineData(false, PreviousDesktopRun.NormalExit)]
    [InlineData(true, PreviousDesktopRun.Unclassified)]
    public void NextProcessReadsCompleteHandoffWithoutMutatingAnyOtherRun(bool hasActive, PreviousDesktopRun expected)
    {
        _ = NewWriter(out var current, out var older, out var staged);
        if (hasActive) File.WriteAllText(older, Line("fixture.older"));
        else File.Move(current, older);
        File.WriteAllText(staged, Line("desktop.returned value=0"));
        var before = _directory.GetFiles("*.log").ToDictionary(file => file.Name, file => File.ReadAllBytes(file.FullName));

        Assert.Equal(expected, new LocalDiagnosticLog(_directory.FullName).ReadPreviousDesktopRun());

        Assert.Equal(before.Count, _directory.GetFiles("*.log").Length);
        foreach (var (file, bytes) in before)
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_directory.FullName, file)));
    }

    [Fact]
    public void ActualBlockedRotationPreservesCurrentAndFlushedCandidateUntilNextWrite()
    {
        var logger = NewWriter(out var current, out var older, out var staged);
        var line = Line("fixture.before");
        var original = string.Concat(Enumerable.Repeat(line, 4096 / line.Length));
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(original), 4096 - line.Length + 1, 4096);
        File.WriteAllText(current, original);
        Directory.CreateDirectory(older);

        logger.Write("fixture.rotation-staged", new IOException("private-failed-rotation"));

        Assert.Equal(original, File.ReadAllText(current));
        var pending = File.ReadAllText(staged);
        Assert.Contains(" fixture.rotation-staged exception=System.IO.IOException", pending);
        Assert.DoesNotContain("private-failed-rotation", pending);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(staged));

        Directory.Delete(older);
        logger.Write("fixture.next");

        Assert.False(File.Exists(staged));
        Assert.Equal(original, File.ReadAllText(older));
        Assert.StartsWith(pending, File.ReadAllText(current), StringComparison.Ordinal);
        Assert.EndsWith(" fixture.next\n", File.ReadAllText(current), StringComparison.Ordinal);
    }

    [Fact]
    public void TruncatedStagedRecordCannotClaimANormalExitAndDoesNotReplaceActive()
    {
        var logger = NewWriter(out var current, out var older, out var staged);
        File.WriteAllText(staged, Stamp + "desktop.returned value=0");
        Assert.Equal(PreviousDesktopRun.Unclassified, new LocalDiagnosticLog(_directory.FullName).ReadPreviousDesktopRun());

        logger.Write("fixture.next");

        Assert.False(File.Exists(staged));
        Assert.False(File.Exists(older));
        var active = File.ReadAllText(current);
        Assert.Contains(" process.start\n", active);
        Assert.Contains(" fixture.next\n", active);
        Assert.DoesNotContain("desktop.returned", active);
    }

    private LocalDiagnosticLog NewWriter(out string current, out string older, out string staged)
    {
        var writer = new LocalDiagnosticLog(_directory.FullName, maxBytes: 4096);
        writer.Write("process.start");
        current = Assert.Single(_directory.GetFiles("*.log")).FullName;
        older = current[..^".log".Length] + ".older.log";
        staged = current[..^".log".Length] + ".rotating.log";
        return writer;
    }

    private static string Line(string code) => Stamp + code + "\n";

    public void Dispose() => _directory.Delete(recursive: true);
}
