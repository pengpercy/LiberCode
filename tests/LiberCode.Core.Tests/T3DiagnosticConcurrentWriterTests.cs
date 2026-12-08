using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using LiberCode.Core.Diagnostics;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3DiagnosticConcurrentWriterTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-concurrent-diagnostic-");

    // Frozen T3 packages/shared/src/logging.test.ts:27–51 uses 100 concurrent
    // records. The app logs selected metadata rather than accepting arbitrary bytes,
    // retains two segments per desktop run, and starts a fresh log on restart.
    [Fact]
    public async Task OneHundredConcurrentAppendsRotateWithoutLossAndKeepRestartSeparate()
    {
        const int bytes = 4096;
        const int writers = 10;
        const int each = 10;
        var sink = new LocalDiagnosticLog(_directory.FullName, bytes);
        sink.Write("process.start");
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var writes = Enumerable.Range(0, writers).Select(async writer =>
        {
            await start.Task;
            await Task.Run(() =>
            {
                for (var index = 0; index < each; index++)
                    sink.Write("fixture.record", value: writer * each + index, phase: "fixture");
            });
        }).ToArray();
        start.SetResult();
        await Task.WhenAll(writes);
        sink.Write("desktop.returned", value: 0);
        var firstRun = _directory.GetFiles("*.log");
        Assert.Equal(2, firstRun.Length);
        var history = Assert.Single(firstRun, file => file.Name.EndsWith(".older.log", StringComparison.Ordinal));
        var current = Assert.Single(firstRun, file => file.Name == history.Name[..^".older.log".Length] + ".log");
        Assert.All(firstRun, file =>
        {
            Assert.InRange(file.Length, 1, bytes);
            Assert.EndsWith("\n", new UTF8Encoding(false, true).GetString(File.ReadAllBytes(file.FullName)));
        });
        var combined = File.ReadAllLines(history.FullName).Concat(File.ReadAllLines(current.FullName)).ToArray();
        Assert.EndsWith(" process.start", combined[0], StringComparison.Ordinal);
        Assert.EndsWith(" desktop.returned value=0", combined[^1], StringComparison.Ordinal);
        var values = combined[1..^1].Select(line =>
        {
            Assert.Contains(" fixture.record phase=fixture value=", line);
            Assert.Equal(2, line.Count(character => character == '='));
            return int.Parse(line.Split('=')[^1], CultureInfo.InvariantCulture);
        }).ToArray();
        Assert.Equal(Enumerable.Range(0, writers * each), values.Order());
        for (var writer = 0; writer < writers; writer++)
            Assert.Equal(Enumerable.Range(writer * each, each), values.Where(value => value / each == writer));

        var previousBytes = firstRun.ToDictionary(file => file.FullName, file => File.ReadAllBytes(file.FullName));
        // This unrelated numbered file must not be silently pruned by diagnostics.
        var unrelated = Path.Combine(_directory.FullName, "async.log.50");
        File.WriteAllText(unrelated, "fixture outside the app's log namespace");
        var restarted = new LocalDiagnosticLog(_directory.FullName, bytes);
        Assert.Equal(PreviousDesktopRun.NormalExit, restarted.ReadPreviousDesktopRun());
        restarted.Write("fixture.record", value: 100);
        foreach (var (path, previous) in previousBytes) Assert.Equal(previous, File.ReadAllBytes(path));
        Assert.Equal("fixture outside the app's log namespace", File.ReadAllText(unrelated));
        var next = Assert.Single(_directory.GetFiles("*.log"), file => !previousBytes.ContainsKey(file.FullName));
        Assert.EndsWith(" fixture.record value=100\n", File.ReadAllText(next.FullName), StringComparison.Ordinal);
    }

    [Fact]
    public void ExceptionMetadataCannotInjectAnExtraLifecycleLineOrLocalPath()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("LoggingMetadataFixture"), AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("FixtureModule");
        var exceptionType = module.DefineType(
            "Synthetic.Exception\n2026-12-04T20:51:34.7591040+08:00 desktop.returned value=0\n/fixture/private-path",
            TypeAttributes.Public, typeof(Exception)).CreateType()!;
        var exception = (Exception)Activator.CreateInstance(exceptionType)!;
        exception.Data["fixture"] = "private-fixture-data";
        Assert.Contains("private-path", exception.GetType().FullName);

        var sink = new LocalDiagnosticLog(_directory.FullName);
        sink.Write("process.start");
        sink.Write("fixture.metadata", exception, phase: "fixture");
        sink.Write("fixture.fake\nprocess.exit");
        var file = Assert.Single(_directory.GetFiles("*.log"));
        var text = File.ReadAllText(file.FullName);

        Assert.Equal(2, File.ReadAllLines(file.FullName).Length);
        Assert.Contains("fixture.metadata phase=fixture exception=<unavailable>", text);
        Assert.DoesNotContain("private-path", text);
        Assert.DoesNotContain("private-fixture-data", text);
        Assert.DoesNotContain("desktop.returned", text);
        Assert.DoesNotContain("process.exit", text);
        Assert.Equal(PreviousDesktopRun.ClosureNotRecorded, new LocalDiagnosticLog(_directory.FullName).ReadPreviousDesktopRun());
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
