using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class NewThreadDraftPreferencesTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-new-thread-preferences-");
    private readonly ModelSelection _model = new("codex", ProviderDriverKind.Codex, "second-model", "high");
    private string Database => Path.Combine(_directory.FullName, "workspace.db");

    [Fact]
    public void ReopensProjectSpecificOptionsWithoutCreatingAThreadAndSeparatesHostIdentity()
    {
        var north = new NewThreadDraftPreferences("/src/same", "north.example", _model, "north.example", true,
            "feature/local", false, ["/src/same/child"]);
        var south = new NewThreadDraftPreferences("/src/same", "south.example", null, null, false, null, false, []);
        using (var engine = new SqliteOrchestrationEngine(Database))
        {
            engine.WriteSetting("project.location:north", "/src/same");
            engine.WriteSetting("project.location:south", "/src/same");
            Assert.NotNull(engine.WriteNewThreadDraft("north", "unsent", null, north));
            Assert.NotNull(engine.WriteNewThreadDraft("south", "", null, south));
        }
        using var reopened = new SqliteOrchestrationEngine(Database);
        var restored = reopened.ReadNewThreadDraft("north")!;
        Assert.Equal("unsent", restored.Body);
        Assert.Equal(_model, restored.Preferences!.Selection);
        Assert.Equal("feature/local", restored.Preferences.BaseBranch);
        Assert.Equal(["/src/same/child"], restored.Preferences.SelectedRepositories);
        Assert.False(restored.Preferences.MatchesProject("/src/same", "south.example"));
        Assert.True(restored.Preferences.MatchesProject("/src/same", "north.example"));
        Assert.Empty(reopened.ReadNewThreadDraft("south")!.Preferences!.SelectedRepositories!);
        Assert.Empty(reopened.ListThreads());

        var model = new ModelDescriptor("second-model", "Second", ProviderDriverKind.Codex, ["high"], "high");
        var provider = new ProviderInstanceInfo("codex", ProviderDriverKind.Codex, "Codex", "", true, true, [model],
            new(RemoteHost: "north.example"));
        Assert.True(restored.Preferences.MatchesProvider(provider));
        Assert.False(restored.Preferences.MatchesProvider(provider with { Models = [] }));
        Assert.False(restored.Preferences.MatchesProvider(provider with { Configuration = new(RemoteHost: "south.example") }));
    }

    [Fact]
    public void EmptyTextWithOptionsClearsOnlyWhenTheExactCreatedRevisionIsConsumed()
    {
        using var engine = new SqliteOrchestrationEngine(Database);
        var thread = engine.CreateThread("p", "Project", "New", _model);
        var old = new NewThreadDraftPreferences("/tmp", null, _model, null, true, "main", false);
        var first = engine.WriteNewThreadDraft("p", "", null, old);
        Assert.NotNull(first);
        var second = engine.WriteNewThreadDraft("p", "", first, old with { BaseBranch = "new" });
        Assert.NotNull(second);
        Assert.Null(engine.WriteNewThreadDraft("p", "stale", first, old));
        Assert.True(engine.TransferNewThreadDraft("p", thread.ThreadId, "", first));
        Assert.Equal(second, engine.ReadNewThreadDraft("p")!.Revision);
        Assert.True(engine.TransferNewThreadDraft("p", thread.ThreadId, "", second));
        Assert.Null(engine.ReadNewThreadDraft("p"));
        Assert.Null(engine.ReadComposerDraft(thread.ThreadId));
        Assert.Empty(engine.GetThread(thread.ThreadId)!.Turns);
    }

    [Fact]
    public void InvalidMetadataDoesNotHideLegacyDraftText()
    {
        using var engine = new SqliteOrchestrationEngine(Database);
        var thread = engine.CreateThread("p", "Project", "New", _model);
        var revision = engine.WriteNewThreadDraft("p", "preserved", null);
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE new_thread_drafts SET preferences_json = 'not-json';";
            cmd.ExecuteNonQuery();
        }
        var restored = engine.ReadNewThreadDraft("p")!;
        Assert.Equal("preserved", restored.Body);
        Assert.Equal(revision, restored.Revision);
        Assert.Null(restored.Preferences);
    }

    [Theory]
    [InlineData("feature/topic", true)]
    [InlineData("origin/release", true)]
    [InlineData("--help", false)]
    [InlineData("main~1", false)]
    [InlineData("branch..other", false)]
    [InlineData("foo//bar", false)]
    [InlineData("foo.lock", false)]
    public void SavedBaseBranchMustBeALiteralRefName(string value, bool safe) =>
        Assert.Equal(safe, NewThreadDraftPreferences.IsSafeBaseBranch(value));

    public void Dispose() => _directory.Delete(recursive: true);
}
