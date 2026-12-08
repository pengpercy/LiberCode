using System.Diagnostics;
using LiberCode.Core.Terminal;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class TerminalPerformanceRegressionTests(ITestOutputHelper output)
{
    private const string LongLineTail = "FIXTURE-LONG-LINE-TAIL";
    private const string Finished = "FIXTURE-OUTPUT-FINISHED";

    [Fact]
    public async Task RealSubprocessOutputIsBoundedAndKeepsTheNewestVisibleData()
    {
        if (!OperatingSystem.IsLinux()) return;
        await ProbeAsync(1_048_576, 1200);
    }

    [LocalPerformanceBaselineTests.LocalBaselineTheory]
    [InlineData(4_194_304, 6000)]
    public async Task OfflineSubprocessOutputBaseline(int longLineBytes, int outputLines)
    {
        if (!OperatingSystem.IsLinux()) return;
        const int warmup = 3, samples = 20;
        for (var i = 0; i < warmup; i++) await ProbeAsync(longLineBytes, outputLines);

        var first = new double[samples];
        var finished = new double[samples];
        for (var i = 0; i < samples; i++)
            (first[i], finished[i]) = await ProbeAsync(longLineBytes, outputLines);

        Emit("terminal-first-output", first);
        Emit("terminal-output-drained", finished);
        void Emit(string metric, double[] values)
        {
            Array.Sort(values);
            output.WriteLine(FormattableString.Invariant(
                $"LC_PERF metric={metric} fixture=terminal-process-v1 backend=redirected-process samples={samples} warmup={warmup} p50_ms={values[9]:F3} p95_ms={values[18]:F3} long_line_bytes={longLineBytes} output_lines={outputLines}"));
        }
    }

    private static async Task<(double FirstMs, double CompleteMs)> ProbeAsync(int longLineBytes, int outputLines)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var start = new ProcessStartInfo("/bin/sh") { WorkingDirectory = Path.GetTempPath() };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("""
            printf 'FIXTURE-OUTPUT-FIRST\n'
            /usr/bin/head -c "$1" /dev/zero | /usr/bin/tr '\000' x
            printf 'FIXTURE-LONG-LINE-TAIL\n'
            i=0
            while [ "$i" -lt "$2" ]; do printf 'fixture row %s deterministic text payload\n' "$i"; i=$((i+1)); done
            printf 'FIXTURE-OUTPUT-FINISHED\n'
            """);
        start.ArgumentList.Add("terminal-fixture");
        start.ArgumentList.Add(longLineBytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(outputLines.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/bin:/bin";
        start.Environment["LC_ALL"] = "C";

        var retained = new TerminalOutputBuffer();
        var first = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        var maxLine = 0;
        var received = 0;
        var longTail = false;
        var time = Stopwatch.GetTimestamp();
        using var session = new TerminalSession("terminal-perf-fixture", start.WorkingDirectory, start, line =>
        {
            if (line == "FIXTURE-OUTPUT-FIRST") first.TrySetResult(Stopwatch.GetElapsedTime(time).TotalMilliseconds);
            if (line.EndsWith(LongLineTail, StringComparison.Ordinal))
                longTail = line.StartsWith('…') && line.Length == TerminalOutputBuffer.MaximumLineCharacters;
            maxLine = Math.Max(maxLine, line.Length);
            received++;
            retained.Append(line);
        });
        Assert.Equal(0, await session.Completion.WaitAsync(deadline.Token));
        var elapsed = Stopwatch.GetElapsedTime(time).TotalMilliseconds;
        var transcript = retained.ReadForPublication();
        Assert.True(longTail);
        Assert.Equal(TerminalOutputBuffer.MaximumLineCharacters, maxLine);
        Assert.Equal(outputLines + 3, received);
        Assert.InRange(transcript.Length, 1, TerminalOutputBuffer.MaximumCharacters);
        Assert.Equal(TerminalOutputBuffer.MaximumLines, transcript.Count(ch => ch == '\n') + 1);
        Assert.DoesNotContain("FIXTURE-OUTPUT-FIRST", transcript);
        Assert.EndsWith(Finished, transcript, StringComparison.Ordinal);
        return (await first.Task.WaitAsync(deadline.Token), elapsed);
    }
}
