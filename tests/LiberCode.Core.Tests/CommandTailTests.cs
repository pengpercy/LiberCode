using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CommandTailTests
{
    [Fact]
    public void BoundedTailStartsOnFreshLineOnlyWithinOneQuarter()
    {
        var lines = string.Join("\n", Enumerable.Range(0, 2000).Select(index => $"line {index}"));
        var tail = TimelineToolOutput.CommandTail(lines, 1000);
        Assert.True(tail.Truncated);
        Assert.InRange(tail.Text.Length, 1, 1000);
        Assert.StartsWith("line ", tail.Text);
        Assert.EndsWith("line 1999", tail.Text);
        Assert.Equal(("klmnop", true), TimelineToolOutput.CommandTail("abcdefgh\nij\nklmnop", 8));
        Assert.Equal(("jk\nlmnop", true), TimelineToolOutput.CommandTail("abcdefgh\nijk\nlmnop", 8));
    }

    [Fact]
    public void CutRespectsCrLfAndWholeTextElements()
    {
        Assert.Equal(("abc\n", false), TimelineToolOutput.CommandTail("abc\n", 4));
        Assert.Equal(("abc", true), TimelineToolOutput.CommandTail("xyz\r\nabc", 4));
        Assert.Equal(("abc", true), TimelineToolOutput.CommandTail("xyz\r\nabc", 5));
        Assert.Equal(("abc", true), TimelineToolOutput.CommandTail("xyz\r\nabc", 3));
        Assert.Equal(("ok", true), TimelineToolOutput.CommandTail("xyz👩🏽‍💻ok", 6));
        Assert.Equal(("ok", true), TimelineToolOutput.CommandTail("xyze\u0301ok", 3));
    }

    [Fact]
    public void OnlyPlainCommandsKeepLongFragmentsAndBothLimitsIncludeTheMarker()
    {
        var text = new string('a', 70_000) + "\nstatus";
        var retained = Assert.IsType<string>(TimelineToolOutput.RetainCommandTail(text));
        Assert.Equal("…\n" + text[^65_534..], retained);
        Assert.Equal("…\nstatus", TimelineToolOutput.RetainTail(text));
        foreach (var prefix in new[] { "\u001b[0m", "\u009b0m" })
            Assert.Equal(TimelineToolOutput.RetainTail(prefix + text), TimelineToolOutput.RetainCommandTail(prefix + text));
        var many = string.Concat(Enumerable.Repeat("line\n", 2000)) + text;
        var capped = Assert.IsType<string>(TimelineToolOutput.RetainCommandTail(many));
        Assert.Equal(retained, capped);
        var log = string.Concat(Enumerable.Repeat("line\n", 20_000)) + "done";
        var shortLines = Assert.IsType<string>(TimelineToolOutput.RetainCommandTail(log));
        Assert.Equal(1000, shortLines.Count(ch => ch == '\n') + 1);
        Assert.StartsWith("…\nline\n", shortLines);
        Assert.EndsWith("done", shortLines);
    }

    [Fact]
    public void BothRecordedCodexFormatsJudgeFailureBeforeClippingAndRespectExplicitExit()
    {
        var output = "<exited with exit code 1>\n" + new string('x', 70_000) + "\ndone";
        foreach (int? exit in new int?[] { null, 0, 1 })
        {
            var app = CodexCliDriver.ProjectNotification("item/completed", JsonSerializer.SerializeToElement(new
            {
                item = new { type = "commandExecution", command = "fixture", aggregatedOutput = output, exitCode = exit }
            }), []);
            var cli = CodexCliDriver.ParseCodexJsonlLine(JsonSerializer.Serialize(new
            {
                type = "item.completed", item = new { type = "command_execution", command = "fixture",
                    aggregated_output = output, exit_code = exit }
            }));
            foreach (var item in new[] { app, cli })
            {
                var evt = Assert.IsType<ProviderStreamEvent>(item);
                Assert.Equal(exit != 0, evt.ToolFailed);
                Assert.Equal("…\n" + output[^65_534..], evt.Detail);
            }
        }
    }
}
