using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ToolSearchDisplayTests
{
    private const string Raw = "src/one.ts:1:export const heading = \"intro\";\n" +
        "src/two.ts:4:export const second = 2;\n" +
        "src/one.ts:3:    export const footer = \"outro\";";
    private const string Pattern = @"export const \w+";

    [Fact]
    public void ExactMarkedRangesAndGroupsSurviveRoundTripWithoutThePattern()
    {
        var plain = GrepOutput.FormatForTimeline(Raw, "src");
        var display = Assert.IsType<ToolSearchDisplay>(GrepOutput.ProjectDisplay(Raw, "src", Pattern, plain));
        Assert.Collection(display.Groups, first =>
        {
            Assert.Equal("src/one.ts", first.Label);
            Assert.Equal<int>([1, 3], first.Lines.Select(row => row.Number));
            Assert.Equal(new ToolSearchMark(4, 19), Assert.Single(first.Lines[1].Marks));
            Assert.Equal("export const heading", Excerpt(first.Lines[0]));
            Assert.Equal("export const footer", Excerpt(first.Lines[1]));
        }, second =>
        {
            Assert.Equal("src/two.ts", second.Label);
            Assert.Equal(4, Assert.Single(second.Lines).Number);
            Assert.Equal("export const second", Excerpt(second.Lines[0]));
        });

        var activity = new TurnActivityItem("test", ActivityKind.Search, "grep", "", "time",
            CommandOutput: plain, Lifecycle: TurnActivityLifecycle.Completed) { SearchDisplay = display };
        var saved = JsonSerializer.Serialize(activity, LiberCodeJsonContext.Default.TurnActivityItem);
        Assert.DoesNotContain("pattern", saved, StringComparison.OrdinalIgnoreCase);
        var restored = JsonSerializer.Deserialize(saved, LiberCodeJsonContext.Default.TurnActivityItem)!;
        Assert.True(GrepOutput.ValidateDisplay(restored.SearchDisplay, restored.CommandOutput));
        Assert.False(GrepOutput.ValidateDisplay(restored.SearchDisplay, "changed unrelated output"));
    }

    [Fact]
    public void UnsupportedOrUntrustedDisplayFallsBackToOriginalAndCannotOutliveItsOutput()
    {
        var plain = GrepOutput.FormatForTimeline(Raw, "src");
        Assert.Null(GrepOutput.ProjectDisplay(Raw, "src", "(?=export)", plain));
        Assert.Null(GrepOutput.ProjectDisplay(Raw, "src", "^", plain));
        Assert.Null(GrepOutput.ProjectDisplay(Raw, "src", new string('x', 129), plain));
        Assert.False(GrepOutput.ValidateDisplay(new ToolSearchDisplay([
            new("src/surrogate.ts", [new(1, "😀", [new(0, 1)])])]), "src/surrogate.ts\n  1: 😀"));
        var display = Assert.IsType<ToolSearchDisplay>(GrepOutput.ProjectDisplay(Raw, "src", Pattern, plain));
        var first = display.Groups[0];
        var corrupt = new ToolSearchDisplay([first with { Lines = [
            first.Lines[0] with { Marks = [new(0, int.MaxValue)] },
            first.Lines[1]] }, display.Groups[1]]);
        Assert.False(GrepOutput.ValidateDisplay(corrupt, plain));

        var projection = new ToolActivityProjection();
        var activities = new List<TurnActivityItem>();
        var activity = new TurnActivityItem("first", ActivityKind.Search, "grep", "", "time",
            CommandOutput: plain, Lifecycle: TurnActivityLifecycle.Completed) { SearchDisplay = display };
        Assert.True(projection.Apply(activities, activity, "opaque-grep", "grep", completed: true));
        var changed = activity with { Id = "second", CommandOutput = "plain changed", SearchDisplay = null };
        Assert.True(projection.Apply(activities, changed, "opaque-grep", "grep", completed: true));
        var item = Assert.Single(activities);
        Assert.Equal("first", item.Id);
        Assert.Equal("plain changed", item.CommandOutput);
        Assert.Null(item.SearchDisplay);
    }

    private static string Excerpt(ToolSearchDisplayLine row)
    {
        var mark = Assert.Single(row.Marks);
        return row.Preview.Substring(mark.Offset, mark.Length);
    }
}
