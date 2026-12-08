using System.Text;
using LiberCode.Core.Diagnostics;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3LocalObservabilityTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-observability-fixture-");

    [Fact]
    public void ExceptionTagsAndNestedMetadataNeverReadMessageOrArbitraryPayload()
    {
        const string credentialText = "wss://fixture.invalid/ws?wsTicket=ticket-synthetic&dpop=proof-synthetic";
        var protectedError = new StructuralOnlyException(credentialText);
        var cycle = new object[1];
        cycle[0] = cycle;
        var wrapper = new InvalidOperationException(credentialText, protectedError);
        wrapper.Data["fixture"] = cycle;
        wrapper.Data["credential"] = credentialText;
        var log = new LocalDiagnosticLog(_directory.FullName);
        log.Write("fixture.failed", wrapper, phase: "fixture");

        var text = File.ReadAllText(Assert.Single(_directory.GetFiles("*.log")).FullName, new UTF8Encoding(false, true));
        Assert.Contains("fixture.failed phase=fixture exception=System.InvalidOperationException", text);
        Assert.Contains(" inner=" + typeof(StructuralOnlyException).FullName, text);
        Assert.DoesNotContain("ticket-synthetic", text);
        Assert.DoesNotContain("proof-synthetic", text);
        Assert.DoesNotContain("fixture.invalid", text);
        Assert.DoesNotContain("wsTicket", text);
        Assert.Equal(0, protectedError.MessageReads);
        Assert.Equal(0, protectedError.DataReads);
        Assert.Single(text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void SynchronousExitStyleRecordIsVisibleOnceBeforeAnyNextWrite()
    {
        var log = new LocalDiagnosticLog(_directory.FullName);
        log.Write("process.exit", value: 0, phase: "fixture");
        var path = Assert.Single(_directory.GetFiles("*.log")).FullName;
        for (var check = 0; check < 2; check++)
        {
            Assert.EndsWith(" process.exit phase=fixture value=0", Assert.Single(File.ReadAllLines(path)), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RealThresholdRotationKeepsEachRetainedSegmentWithinItsConfiguredByteLimit()
    {
        const int cap = 4096;
        var log = new LocalDiagnosticLog(_directory.FullName, maxBytes: cap);
        for (var i = 0; i < 256; i++)
            log.Write("fixture.threshold", new IOException("ignored-synthetic-message"), i, "fixture");

        var files = _directory.GetFiles("*.log");
        Assert.Equal(2, files.Length);
        Assert.Contains(files, file => file.Name.EndsWith(".older.log", StringComparison.Ordinal));
        Assert.All(files, file =>
        {
            Assert.InRange(file.Length, 1, cap);
            Assert.EndsWith("\n", File.ReadAllText(file.FullName, new UTF8Encoding(false, true)), StringComparison.Ordinal);
        });
        Assert.Contains(" value=255 exception=System.IO.IOException",
            File.ReadAllText(Assert.Single(files, file => !file.Name.EndsWith(".older.log", StringComparison.Ordinal)).FullName));
    }

    private sealed class StructuralOnlyException(string message) : Exception(message)
    {
        public int MessageReads { get; private set; }
        public int DataReads { get; private set; }
        public override string Message { get { MessageReads++; throw new InvalidOperationException("Not structural."); } }
        public override System.Collections.IDictionary Data { get { DataReads++; throw new InvalidOperationException("Not structural."); } }
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
