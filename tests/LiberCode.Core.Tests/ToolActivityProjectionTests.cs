using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ToolActivityProjectionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstFileCompletionBindsOnlyOnceWhetherOrNotStartWasObserved(bool startObserved)
    {
        var projection = new ToolActivityProjection();
        var items = new List<TurnActivityItem>();
        var display = new TurnActivityItem("local-row", ActivityKind.FileEdit, "a.ts", "a.ts", "recorded",
            ChangedFiles: ["a.ts"]);
        if (startObserved)
        {
            Assert.True(projection.Apply(items, display, "provider-item", "file_change", completed: false));
            Assert.Equal(TurnActivityLifecycle.Running, Assert.Single(items).Lifecycle);
        }

        Assert.True(projection.CanBindFirstFileCompletion(items, "provider-item", "a.ts"));
        Assert.True(projection.Apply(items, display, "provider-item", "file_change", completed: true));
        var completed = Assert.Single(items);
        Assert.Equal(TurnActivityLifecycle.Completed, completed.Lifecycle);
        Assert.Equal(["a.ts"], completed.ChangedFiles);
        Assert.Null(completed.CommandOutput);
        Assert.False(projection.CanBindFirstFileCompletion(items, "provider-item", "a.ts"));
        Assert.False(projection.Apply(items, display, "provider-item", "file_change", completed: true));
    }

    [Fact]
    public void TerminalFileBDoesNotAcquirePreviewAuthorityFromRunningFileA()
    {
        var projection = new ToolActivityProjection();
        var items = new List<TurnActivityItem>();
        var a = new TurnActivityItem("local-row", ActivityKind.FileEdit, "a.ts", "a.ts", "recorded",
            ChangedFiles: ["a.ts"]);
        var b = a with { Title = "b.ts", Detail = "b.ts", ChangedFiles = ["b.ts"] };
        projection.Apply(items, a, "provider-item", "file_change", completed: false);

        Assert.True(projection.CanBindFirstFileCompletion(items, "provider-item", "a.ts"));
        Assert.False(projection.CanBindFirstFileCompletion(items, "provider-item", "b.ts"));
        projection.Apply(items, b, "provider-item", "file_change", completed: true);
        var projected = Assert.Single(items);
        Assert.Equal(["b.ts"], projected.ChangedFiles); // ordinary display can merge; that is not a grant.
        Assert.Equal(TurnActivityLifecycle.Completed, projected.Lifecycle);
        Assert.Null(projected.CommandOutput);
        Assert.False(projection.CanBindFirstFileCompletion(items, "provider-item", "a.ts"));
        Assert.False(projection.CanBindFirstFileCompletion(items, "provider-item", "b.ts"));
    }

    [Fact]
    public void ReturningToTheOriginalRunningFileDoesNotEraseAnInconsistentBinding()
    {
        var projection = new ToolActivityProjection();
        var items = new List<TurnActivityItem>();
        var a = new TurnActivityItem("local-row", ActivityKind.FileEdit, "a.ts", "a.ts", "recorded",
            ChangedFiles: ["a.ts"]);
        var b = a with { Title = "b.ts", Detail = "b.ts", ChangedFiles = ["b.ts"] };
        projection.Apply(items, a, "provider-item", "file_change", completed: false);
        Assert.True(projection.CanBindFirstFileCompletion(items, "provider-item", "a.ts"));

        projection.Apply(items, b, "provider-item", "file_change", completed: false);
        Assert.Equal(["b.ts"], Assert.Single(items).ChangedFiles);
        Assert.False(projection.CanBindFirstFileCompletion(items, "provider-item", "a.ts"));
        Assert.False(projection.CanBindFirstFileCompletion(items, "provider-item", "b.ts"));

        projection.Apply(items, a, "provider-item", "file_change", completed: false);
        var projected = Assert.Single(items);
        Assert.Equal(TurnActivityLifecycle.Running, projected.Lifecycle);
        Assert.Equal(["a.ts"], projected.ChangedFiles);
        Assert.Null(projected.CommandOutput);
        Assert.False(projection.CanBindFirstFileCompletion(items, "provider-item", "a.ts"));
        projection.Apply(items, a, "provider-item", "file_change", completed: true);
        Assert.False(projection.CanBindFirstFileCompletion(items, "provider-item", "a.ts"));
    }

    [Fact]
    public void RepeatedKeyedStartAndCompletionKeepChronologicalRowAndMergeDetails()
    {
        var projection = new ToolActivityProjection();
        var items = new List<TurnActivityItem>();
        var start = new TurnActivityItem("key", ActivityKind.Command, "build project", "input", "first");
        var completion = new TurnActivityItem("key", ActivityKind.Tool, "shell", "", "second",
            AddedLines: 0, CommandOutput: "output", ChangedFiles: ["src/example"]);
        Assert.True(projection.Apply(items, start, "key", "shell", completed: false));
        Assert.False(projection.Apply(items, start, "key", "shell", completed: false));
        items.Add(new("between", ActivityKind.Reasoning, "thinking", "", "between"));
        Assert.True(projection.Apply(items, completion, "key", "shell", completed: true));
        Assert.False(projection.Apply(items, completion with { ChangedFiles = ["src/example"] }, "key", "shell", completed: true));
        Assert.Collection(items, x =>
        {
            Assert.Equal("key", x.Id);
            Assert.Equal("first", x.Timestamp);
            Assert.Equal(ActivityKind.Command, x.Kind);
            Assert.Equal("build project", x.Title);
            Assert.Equal("input", x.Detail);
            Assert.Equal("output", x.CommandOutput);
            Assert.Equal(0, x.AddedLines);
            Assert.Equal(TurnActivityLifecycle.Completed, x.Lifecycle);
            Assert.Equal(["src/example"], x.ChangedFiles);
        }, x => Assert.Equal("between", x.Id));
    }

    [Fact]
    public void CompletionBeforeStartRemainsTerminalAndLateStartOnlyFillsMissingFields()
    {
        var projection = new ToolActivityProjection();
        var items = new List<TurnActivityItem>();
        var end = new TurnActivityItem("key", ActivityKind.Tool, "shell", "terminal detail", "first observed",
            CommandOutput: "final output");
        var start = new TurnActivityItem("key", ActivityKind.Command, "build project", "start detail", "later observed",
            CommandOutput: "begin output", ChangedFiles: ["known file"]);
        Assert.True(projection.Apply(items, end, "key", "shell", completed: true));
        Assert.True(projection.Apply(items, start, "key", "shell", completed: false));
        Assert.False(projection.Apply(items, start, "key", "shell", completed: false));
        var row = Assert.Single(items);
        Assert.Equal("first observed", row.Timestamp);
        Assert.Equal("terminal detail", row.Detail);
        Assert.Equal("build project", row.Title);
        Assert.Equal("final output", row.CommandOutput);
        Assert.Equal(ActivityKind.Command, row.Kind);
        Assert.Equal(TurnActivityLifecycle.Completed, row.Lifecycle);
        Assert.Equal(["known file"], row.ChangedFiles);
    }

    [Fact]
    public void RepeatedCompletionDoesNotDowngradeAnExplicitFailure()
    {
        var projection = new ToolActivityProjection();
        var items = new List<TurnActivityItem>();
        var row = new TurnActivityItem("key", ActivityKind.Tool, "tool", "", "first");
        projection.Apply(items, row, "key", "tool", completed: false);
        Assert.Equal(TurnActivityLifecycle.Running, Assert.Single(items).Lifecycle);
        projection.Apply(items, row, "key", "tool", completed: true);
        projection.Apply(items, row with { Lifecycle = TurnActivityLifecycle.Failed, CommandOutput = "failure output" }, "key", "tool", completed: true);
        Assert.False(projection.Apply(items, row with { Lifecycle = TurnActivityLifecycle.Completed, CommandOutput = "success output" }, "key", "tool", completed: true));
        var failed = Assert.Single(items);
        Assert.Equal(TurnActivityLifecycle.Failed, failed.Lifecycle);
        Assert.Equal("failure output", failed.CommandOutput);
    }

    [Fact]
    public void AnonymousCompletionOnlyMatchesOneOutstandingCompatibleCall()
    {
        var projection = new ToolActivityProjection();
        var items = new List<TurnActivityItem>();
        TurnActivityItem Tool(string id, ActivityKind kind = ActivityKind.Command) => new(id, kind, "shell", "", id);
        projection.Apply(items, Tool("first"), null, "shell", completed: false);
        projection.Apply(items, Tool("mismatched", ActivityKind.FileEdit), null, "shell", completed: true);
        projection.Apply(items, Tool("finish") with { CommandOutput = "answer" }, null, "shell", completed: true);
        Assert.Equal(["first", "mismatched"], items.Select(item => item.Id));
        Assert.Equal("answer", items[0].CommandOutput);

        projection.Apply(items, Tool("second"), null, "shell", completed: false);
        projection.Apply(items, Tool("third"), null, "shell", completed: false);
        projection.Apply(items, Tool("ambiguous") with { CommandOutput = "unattributed" }, null, "shell", completed: true);
        Assert.Equal(["first", "mismatched", "second", "third", "ambiguous"], items.Select(item => item.Id));
        Assert.Null(items[2].CommandOutput);
        Assert.Null(items[3].CommandOutput);
        Assert.Equal("unattributed", items[4].CommandOutput);
    }

    [Fact]
    public void ProviderCorrelationNeverConsumesAnAnonymousOrDifferentKeyedCall()
    {
        var projection = new ToolActivityProjection();
        var items = new List<TurnActivityItem>();
        TurnActivityItem Tool(string id) => new(id, ActivityKind.Tool, "shell", "", id);
        projection.Apply(items, Tool("anon"), null, "shell", completed: false);
        projection.Apply(items, Tool("one"), "one", "shell", completed: false);
        projection.Apply(items, Tool("two"), "two", "shell", completed: false);
        projection.Apply(items, Tool("one") with { CommandOutput = "keyed" }, "one", "shell", completed: true);
        projection.Apply(items, Tool("anonymous end") with { CommandOutput = "anonymous" }, null, "shell", completed: true);
        Assert.Equal(["anon", "one", "two"], items.Select(item => item.Id));
        Assert.Equal("anonymous", items[0].CommandOutput);
        Assert.Equal("keyed", items[1].CommandOutput);
        Assert.Null(items[2].CommandOutput);
    }
}
