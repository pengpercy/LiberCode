using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectSetupActionTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(9, false)]
    [InlineData(0, true)]
    public async Task IgnoresNoncooperativeRunThatCompletesAfterCancellation(int exit, bool transportFailure)
    {
        using var lifetime = new CancellationTokenSource();
        var response = new TaskCompletionSource<(int, string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var machine = new ProjectMachine("offline-fixture", (directory, _, args, _, _, token) =>
        {
            Assert.Equal("/fixture/worktree", directory);
            Assert.Equal(new[] { "-c", "fixture-command" }, args);
            Assert.Equal(lifetime.Token, token);
            return response.Task; // Deliberately ignores cancellation.
        });
        var run = ProjectSetupAction.RunAsync(machine, "/fixture/worktree", new("a", "Fixture A", "fixture-command"), lifetime.Token);
        Assert.False(run.IsCompleted);
        lifetime.Cancel();
        if (transportFailure) response.SetException(new IOException("stale transport output"));
        else response.SetResult((exit, "stale stdout", "stale stderr"));
        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(lifetime.Token, canceled.CancellationToken);
    }

    [Fact]
    public async Task UncancelledFailureKeepsOutputWithItsOwnAction()
    {
        var machine = new ProjectMachine("offline-fixture", (directory, _, _, input, _, _) =>
            Task.FromResult(directory switch
            {
                "/fixture/a" => (9, "", "output-a"),
                "/fixture/b" => (7, "", "output-b"),
                _ => throw new InvalidOperationException("Unexpected fixture")
            }));
        var a = new ProjectAction("a", "Fixture A", "fixture-a");
        var b = new ProjectAction("b", "Fixture B", "fixture-b");
        var failureA = await Assert.ThrowsAsync<IOException>(() => ProjectSetupAction.RunAsync(machine, "/fixture/a", a, default));
        var failureB = await Assert.ThrowsAsync<IOException>(() => ProjectSetupAction.RunAsync(machine, "/fixture/b", b, default));
        Assert.Contains("Fixture A (9)", failureA.Message);
        Assert.Contains("output-a", failureA.Message);
        Assert.DoesNotContain("output-b", failureA.Message);
        Assert.Contains("Fixture B (7)", failureB.Message);
        Assert.Contains("output-b", failureB.Message);
        Assert.DoesNotContain("output-a", failureB.Message);
    }
}
