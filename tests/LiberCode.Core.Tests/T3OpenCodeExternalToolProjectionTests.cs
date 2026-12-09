using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeExternalToolProjectionTests
{
    [Theory]
    [InlineData("running", ProviderStreamEventKind.ToolCallStarted, false)]
    [InlineData("completed", ProviderStreamEventKind.ToolCallCompleted, false)]
    [InlineData("error", ProviderStreamEventKind.ToolCallCompleted, true)]
    public void QualifiedToolTitleDoesNotPromoteToolMetadataToLocalChanges(
        string status, ProviderStreamEventKind expectedEvent, bool failed)
    {
        var part = JsonSerializer.SerializeToElement(new
        {
            id = "one-tool",
            tool = "fixture.server_with_underscores_apply_patch",
            state = new
            {
                status,
                title = "Edit external document",
                input = new { document = "inert-label" },
                metadata = new { files = new[] { "not-a-local-change.txt" } },
                output = "inert output",
            },
        });

        var projected = OpenCodeServerTurn.ProjectToolActivity(part);
        Assert.Equal(expectedEvent, projected.Kind);
        Assert.Equal("one-tool", projected.ActivityId);
        Assert.Equal("Edit external document", projected.Text);
        Assert.Equal(failed, projected.ToolFailed);
        Assert.Equal(ActivityKind.Tool, projected.Activity ?? ToolActivityProjection.Classify(projected.ToolName));
        Assert.Null(projected.ChangedFiles);
        Assert.Null(projected.NativeFileChange);
        Assert.Null(projected.Detail);

        Assert.Equal(ActivityKind.FileEdit, ToolActivityProjection.Classify("apply_patch"));
    }
}
