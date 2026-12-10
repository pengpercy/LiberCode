using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3CodexMultiFileProjectionTests
{
    [Fact]
    public void CompletedFileChangeCarriesAllProviderPathsAsLiteralMetadata()
    {
        using var body = JsonDocument.Parse("""
            {"item":{"id":"synthetic-patch","type":"fileChange","changes":[
                {"path":"old-label.ts","kind":{"type":"update","move_path":"new-label.ts"}},
                {"path":"removed-label.ts","kind":{"type":"delete"}},
                {"path":"added-label.ts","kind":{"type":"add"}}
            ]}}
            """);

        var projected = Assert.IsType<ProviderStreamEvent>(
            CodexCliDriver.ProjectNotification("item/completed", body.RootElement, new(StringComparer.Ordinal)));
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, projected.Kind);
        Assert.Equal(ActivityKind.FileEdit, projected.Activity);
        Assert.Equal("synthetic-patch", projected.ActivityId);
        Assert.Equal(new[] { "old-label.ts", "removed-label.ts", "added-label.ts" }, projected.ChangedFiles);
    }
}
