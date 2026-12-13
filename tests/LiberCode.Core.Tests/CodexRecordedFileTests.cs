using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexRecordedFileTests
{
    [Theory]
    [InlineData("add", "")]
    [InlineData("delete", "")]
    [InlineData("add", "@@ -1 +1 @@\n-raw\n+text")]
    [InlineData("delete", "diff --git a/other b/other\n")]
    public void CompletedSingleFileKeepsRawSideOutOfActivityOutput(string operation, string content)
    {
        var evt = Project(Change(operation, JsonSerializer.Serialize(content)));
        Assert.Equal(ActivityKind.FileEdit, evt.Activity);
        Assert.Equal("file with spaces.ts", evt.Text);
        Assert.Null(evt.Detail);
        var evidence = Assert.IsType<ProviderNativeFileChange>(evt.NativeFileChange);
        Assert.Equal(evt.Text, evidence.File);
        Assert.Equal(operation == "add" ? content : null, evidence.NewText);
        Assert.Equal(operation == "delete" ? content : null, evidence.OldText);
        Assert.Null(evidence.Patch);
    }

    [Fact]
    public void NoInferredOperationOrIncompleteSnapshot()
    {
        var one = Change("add", "\"text\"");
        Assert.Null(Project(one, method: "item/started").NativeFileChange);
        Assert.Null(Project(one, id: "").NativeFileChange);
        foreach (var state in new[] { "inProgress", "rejected", "declined", "failed", "cancelled", "" })
            Assert.Null(Project(one, state).NativeFileChange);
        foreach (var changes in new[] { Change("update", "\"text\""), Change("delete", "null"),
            Change("add", "{}"), Change("add", "true"), one + "," + one,
            Change("delete", JsonSerializer.Serialize(new string('a', 16385))) })
            Assert.Null(Project(changes).NativeFileChange);
    }

    private static string Change(string operation, string value) =>
        $$"""{"path":"file with spaces.ts","kind":{"type":"{{operation}}"},"diff":{{value}} }""";

    private static ProviderStreamEvent Project(string changes, string status = "completed",
        string method = "item/completed", string id = "edit")
    {
        using var doc = JsonDocument.Parse($$"""
            {"threadId":"local","turnId":"one","item":{"type":"fileChange","status":"{{status}}",
              "id":"{{id}}","changes":[{{changes}}] } }
            """);
        return Assert.IsType<ProviderStreamEvent>(CodexCliDriver.ProjectNotification(method, doc.RootElement, new()));
    }
}
