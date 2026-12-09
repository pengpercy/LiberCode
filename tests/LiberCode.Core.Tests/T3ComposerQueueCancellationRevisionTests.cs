using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerQueueCancellationRevisionTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-queue-cancel-revision-");
    private static readonly ModelSelection Model = new("fixture", ProviderDriverKind.Codex, "synthetic", "");
    private SqliteOrchestrationEngine Open() => new(Path.Combine(_fixture.FullName, "queue.db"));

    [Fact]
    public void RefusesToRemoveAnotherWindowsEditedPromptThenAcceptsTheCurrentSnapshot()
    {
        using var first = Open();
        using var second = Open();
        var row = CreatePrompt(first);
        var stale = Assert.Single(first.ReadComposerQueue());
        Assert.True(second.TryEditComposerPromptText(row, "newer draft"));
        Assert.False(first.TryRemoveComposerPrompt(stale));

        var current = Assert.Single(first.ReadComposerQueue());
        Assert.Equal("newer draft", current.Text);
        Assert.False(first.TryRemoveComposerPrompt(current with { ThreadId = "another-thread" }));
        Assert.True(first.TryRemoveComposerPrompt(current));
        Assert.Empty(second.ReadComposerQueue());
    }

    [Fact]
    public void NewlyClaimedPromptRequiresTheClaimedRecoverySnapshot()
    {
        using var engine = Open();
        var row = CreatePrompt(engine);
        Assert.True(engine.TryClaimComposerPrompt(row.ThreadId, row.Id));
        Assert.False(engine.TryRemoveComposerPrompt(row));
        var recovered = Assert.Single(engine.ReadComposerQueue());
        Assert.True(recovered.Claimed);
        Assert.True(engine.TryRemoveComposerPrompt(recovered));
        Assert.False(engine.TryRemoveComposerPrompt(recovered));
    }

    private static StoredComposerPrompt CreatePrompt(SqliteOrchestrationEngine engine)
    {
        var thread = engine.CreateThread("fixture", "Fixture", "Fixture thread", Model);
        var row = new StoredComposerPrompt(Guid.NewGuid(), thread.ThreadId, "older draft", Model, null, null, 1);
        Assert.True(engine.TryQueueComposerPrompt(row, promote: false));
        return row;
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
