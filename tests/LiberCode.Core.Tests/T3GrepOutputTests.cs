using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3GrepOutputTests
{
    [Fact]
    public void ReadsOpenCodeGroupsNoteAndColonContainingHeading()
    {
        var output = string.Join('\n', "Found 3 matches", "/repo/src/one.ts:",
            "  Line 1: export const heading = \"intro\";", "", "  Line 3: export const footer = \"outro\";", "", "",
            "/repo/src/two.ts:", "  Line 1: export const second = 2;", "",
            "(Results are truncated. Consider using a more specific path or pattern.)");
        AssertResults(output, "/repo/src",
            new("/repo/src/one.ts", 1, "export const heading = \"intro\";"),
            new("/repo/src/one.ts", 3, "export const footer = \"outro\";"),
            new("/repo/src/two.ts", 1, "export const second = 2;"),
            new("/repo/src", Preview: "(Results are truncated. Consider using a more specific path or pattern.)"));
        AssertResults("Found 1 matches\n/tmp/a:12:b.txt:\n  Line 2: needle second\n", "/tmp",
            new GrepMatch("/tmp/a:12:b.txt", 2, "needle second"));
    }

    [Fact]
    public void ReadsRipgrepInlineAndHeadingFormsIncludingLiteralSpacesAndColons()
    {
        AssertResults("src/a.ts:4:const a = 1;\nC:\\w\\b.ts:9:b: 2", ".",
            new("src/a.ts", 4, "const a = 1;"), new(@"C:\w\b.ts", 9, "b: 2"));
        AssertResults("/tmp/a:12:b.txt:", "/tmp", new GrepMatch("/tmp/a", 12, "b.txt:"));
        AssertResults("a.ts:1:needle:\nLine 2:3:needle", ".",
            new("a.ts", 1, "needle:"), new("Line 2", 3, "needle"));
        AssertResults("src/a.ts\n4:  const a = 1;\n7:a();", ".",
            new("src/a.ts", 4, "  const a = 1;"), new("src/a.ts", 7, "a();"));
        AssertResults("docs/Release notes.md \n2:match\n\ndocs/Release notes.md\n6:another match", ".",
            new("docs/Release notes.md ", 2, "match"), new("docs/Release notes.md", 6, "another match"));
        AssertResults("README.md\n1:needle first\n\ndocs/Release notes:12:draft.md\n2:needle second\n", ".",
            new("README.md", 1, "needle first"), new("docs/Release notes:12:draft.md", 2, "needle second"));
        AssertResults("README.md\n1:needle first\n\n2026:12:draft.md\n2:at 10:30:00 needle", ".",
            new("README.md", 1, "needle first"), new("2026:12:draft.md", 2, "at 10:30:00 needle"));
        AssertResults("(notes:12:draft.md)\n2:needle", ".", new GrepMatch("(notes:12:draft.md)", 2, "needle"));
        AssertResults(" notes.md\n2:needle", ".", new GrepMatch(" notes.md", 2, "needle"));
        AssertResults("a.ts:1:first\na.ts:2:second\n2026:notes.md:3:third", ".",
            new("a.ts", 1, "first"), new("a.ts", 2, "second"), new("2026:notes.md", 3, "third"));
    }

    [Fact]
    public void ReadsGeminiFileAndLNumberedForm()
    {
        const string output = "Found 2 matches for pattern \"needle\" in path \"src\":\n---\nFile: one.ts\nL2: const needle = 1;\n---\nFile: two.ts\nL7: needle();\n---";
        AssertResults(output, "src", new("one.ts", 2, "const needle = 1;"), new("two.ts", 7, "needle();"));
    }

    [Theory]
    [InlineData("/repo/a.ts\n/repo/b.ts")]
    [InlineData("No files found")]
    public void KeepsListingsAndNoMatchesRaw(string output)
    {
        Assert.Null(GrepOutput.Parse(output, "/repo"));
        Assert.Equal(output, GrepOutput.FormatForTimeline(output, "/repo"));
    }

    [Fact]
    public void KeepsFileAndLineEvenWhenMatchedTextExceedsTheSharedBudget()
    {
        var longText = new string('x', 5000);
        AssertResults($"a.ts:1:{longText}\na.ts:2:{longText}\na.ts:3:short", ".",
            new("a.ts", 1, longText), new("a.ts", 2), new("a.ts", 3, "short"));
    }

    [Fact]
    public void ActualOpenCodeNotificationProjectsOnlySuccessfulNativeGrepAndKeepsPlainText()
    {
        var grep = OpenCodeServerTurn.ProjectToolActivity(JsonSerializer.SerializeToElement(new
        {
            tool = "grep", id = "one", state = new { status = "completed", input = new { path = "/repo" },
                output = "src/a.ts:4:[link](http://fixture.invalid)\nsrc/a.ts:7:a()\n../outside:9:plain" },
        }));
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, grep.Kind);
        Assert.Equal("one", grep.ActivityId);
        Assert.Equal("src/a.ts\n  4: [link](http://fixture.invalid)\n  7: a()\n\n../outside\n  9: plain", grep.Detail);
        Assert.Null(grep.ChangedFiles);

        foreach (var (tool, status) in new[] { ("glob", "completed"), ("websearch", "completed"), ("grep", "running"), ("grep", "error") })
            Assert.Null(OpenCodeServerTurn.ProjectToolActivity(JsonSerializer.SerializeToElement(new
            {
                tool, state = new { status, output = "src/file:2:listing" },
            })).Detail);
    }

    [Fact]
    public void InterleavedNativeSearchOutputGroupsExactLabelsAndPreservesSourceWhitespace()
    {
        var projected = OpenCodeServerTurn.ProjectToolActivity(JsonSerializer.SerializeToElement(new
        {
            tool = "grep", state = new { status = "completed", input = new { path = "/repo" },
                output = "src/one.ts:2:  const needle = 1;\r\nsrc/two.ts:7:needle()\r\n" +
                    "src/one.ts:9:\treturn needle;\r\nsrc/One.ts:11:\r\n" +
                    "src/one.ts:12:\r\n" },
        }));
        Assert.Equal("src/one.ts\n  2:   const needle = 1;\n  9: \treturn needle;\n  12:\n\n" +
            "src/two.ts\n  7: needle()\n\nsrc/One.ts\n  11:", projected.Detail);
        Assert.Null(projected.ChangedFiles);
        Assert.Equal("a.ts\nb.ts", GrepOutput.FormatForTimeline("a.ts\nb.ts", "."));
    }

    [Fact]
    public void ActualAcpSearchUpdatesUseLocalScopeAndNeverGrantFileAffordances()
    {
        var projected = ParseAcp("Find matches", "src",
            "Found 2 matches for pattern \"needle\" in path \"src\":\nFile: one.ts\nL2: needle();\nFile: two.ts\nL7: altro();");
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, projected.Kind);
        Assert.Equal(ActivityKind.Search, projected.Activity);
        Assert.Equal("one.ts\n  2: needle();\n\ntwo.ts\n  7: altro();", projected.Detail);
        Assert.Null(projected.ChangedFiles);
        var activities = new List<TurnActivityItem>();
        var projection = new ToolActivityProjection();
        projection.Apply(activities, new("one", ActivityKind.Search, "Search", "", "", CommandOutput: projected.Detail),
            projected.ActivityId, null, completed: true);
        Assert.Null(TimelineToolOutput.MatchReferencedFile(Assert.Single(activities),
            [new("one.ts", "/elsewhere/one.ts", "2", "", "TS")]));

        Assert.Null(ParseAcp("Web search", "src", "one.ts:2:x").Detail);
        Assert.Null(ParseAcp("Glob", "src", "one.ts:2:x").Detail);
        Assert.Null(ParseAcp("Find matches", "http://fixture.invalid", "one.ts:2:x").Detail);
        Assert.Null(ParseAcp("Find matches", @"\\fixture\share", "one.ts:2:x").Detail);
        Assert.Null(ParseAcp("Find matches", "", "one.ts:2:x").Detail);
        Assert.Equal("No files found", ParseAcp("Find matches", "src", "No files found").Detail);
        Assert.Equal("notes:12:draft.ts", ParseAcp("Find files", "src", "notes:12:draft.ts").Detail);
        Assert.Equal("one.ts\n  2: x", ParseAcp("grep", "src", "one.ts:2:x").Detail);

        static ProviderStreamEvent ParseAcp(string title, string path, string output)
        {
            var notification = JsonSerializer.Serialize(new
            {
                method = "session/update", @params = new { update = new
                {
                    sessionUpdate = "tool_call_update", status = "completed", kind = "search", title,
                    toolCallId = "grep-1", rawInput = new { path }, rawOutput = output,
                } },
            });
            return Assert.IsType<ProviderStreamEvent>(AcpClientDriver.ParseAcpNotificationLine(notification));
        }
    }

    [Theory]
    [InlineData("src.ts:0:invalid")]
    [InlineData("src.ts:99999999999999999999:invalid")]
    [InlineData("src.ts\n2:needle\n3-context isn't a match")]
    public void UncertainOrOutOfRangeInputFallsBackToPlainText(string output)
    {
        Assert.Null(GrepOutput.Parse(output, "."));
        Assert.Equal(output, GrepOutput.FormatForTimeline(output, "."));
    }

    private static void AssertResults(string output, string root, params GrepMatch[] matches) =>
        Assert.Equal(matches, Assert.IsAssignableFrom<IReadOnlyList<GrepMatch>>(GrepOutput.Parse(output, root)));
}
