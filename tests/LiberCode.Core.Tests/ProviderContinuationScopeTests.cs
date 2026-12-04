using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderContinuationScopeTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("libercode-continuation-");

    [Fact]
    public void ExplicitExistingHomeAndWorkspaceMustMatchTheLocalLaunch()
    {
        var home = _folder.CreateSubdirectory("home").FullName;
        var otherHome = _folder.CreateSubdirectory("other-home").FullName;
        var work = _folder.CreateSubdirectory("work").FullName;
        var otherWork = _folder.CreateSubdirectory("other-work").FullName;
        const ProviderDriverKind driver = ProviderDriverKind.Claude;
        const string host = "machine/user";
        string[] launch = ["/path/to/claude", "same-config"];
        string? Key(string? path, string cwd, string machine = host, bool remote = false,
            ProviderDriverKind kind = driver, string[]? settings = null) =>
            ProviderContinuationScope.LocalHome(kind, remote, path, machine, cwd, settings ?? launch);

        var scope = Key(home, work);
        Assert.NotNull(scope);
        Assert.Equal(scope, Key(home + Path.DirectorySeparatorChar, work));
        Assert.NotEqual(scope, Key(otherHome, work));
        Assert.NotEqual(scope, Key(home, otherWork));
        Assert.NotEqual(scope, Key(home, work, machine: "other-machine/user"));
        Assert.NotEqual(scope, Key(home, work, kind: ProviderDriverKind.Codex));
        Assert.NotEqual(scope, Key(home, work, settings: ["/another/claude", "same-config"]));
        Assert.Null(Key(home, work, remote: true));
        Assert.Null(Key(home, work, kind: ProviderDriverKind.Antigravity));
        Assert.Null(Key(null, work));
        Assert.Null(Key("not-an-absolute-home", work));
        Assert.Null(Key(Path.Combine(home, "missing"), work));
    }

    [Fact]
    public void RetargetedSymlinkCannotReviveAPersistedCheckpoint()
    {
        if (OperatingSystem.IsWindows()) return;
        var first = _folder.CreateSubdirectory("first").CreateSubdirectory("profile").FullName;
        var second = _folder.CreateSubdirectory("second").CreateSubdirectory("profile").FullName;
        var link = Path.Combine(_folder.FullName, "link");
        Directory.CreateSymbolicLink(link, Path.GetDirectoryName(first)!);
        string? Key(string home) => ProviderContinuationScope.LocalHome(ProviderDriverKind.Claude, false,
            home, "machine/user", _folder.FullName, ["/path/to/claude", "settings"]);

        var linkedHome = Path.Combine(link, "profile");
        var before = Key(linkedHome);
        Assert.NotNull(before);
        Assert.NotEqual(Key(first), before);
        Directory.Delete(link);
        Directory.CreateSymbolicLink(link, Path.GetDirectoryName(second)!);
        Assert.NotNull(Key(linkedHome));
        Assert.NotEqual(before, Key(linkedHome));
    }

    [Fact]
    public void PersistedGroupResumesOnlyBoundSessionAndMissingGroupFallsBackToTranscript()
    {
        ModelSelection source = new("source", ProviderDriverKind.Claude, "sonnet", "high");
        ModelSelection target = source with { InstanceId = "second" };
        ModelSelection foreign = source with { InstanceId = "remote" };
        var db = Path.Combine(_folder.FullName, "workspace.db");
        string id;
        using (var store = new SqliteOrchestrationEngine(db))
        {
            id = store.CreateThread("p", "P", "Continuation", source).ThreadId;
            store.AppendTurn(id, "legacy", "kept in old scope", source,
                execution: new(source, null, null, "legacy", "legacy-id"));
            store.AppendTurn(id, "original", "shared local account", source,
                execution: new(source, source, null, "source-scope", "native-original", ContinuationScope: "shared"));
            store.AppendTurn(id, "foreign question", "different account", foreign,
                execution: new(foreign, source, null, "remote", "foreign-id"));
        }

        using var reopened = new SqliteOrchestrationEngine(db);
        var history = reopened.GetThread(id)!.Turns;
        Assert.Equal("legacy-id", ProviderHandoffPlanner.FindCheckpoint(history, "legacy")?.SessionId);
        Assert.Null(ProviderHandoffPlanner.FindCheckpoint(history, "target-scope"));
        Assert.Null(ProviderHandoffPlanner.FindCheckpoint(history, "target-scope", "different"));
        var sameGroup = ProviderHandoffPlanner.FindCheckpoint(history, "target-scope", "shared");
        Assert.Equal("native-original", sameGroup?.SessionId);
        var handoff = ProviderHandoffPlanner.Plan(history, "target-scope", sameGroup);
        Assert.Equal("native-original", handoff.NativeSessionId);
        Assert.Equal("delta_since_target_last_seen", handoff.Strategy);
        Assert.Contains("foreign question", handoff.Context);
        Assert.DoesNotContain("shared local account", handoff.Context);
        var incompatible = ProviderHandoffPlanner.Plan(history, "target-scope", null);
        Assert.Null(incompatible.NativeSessionId);
        Assert.Equal("full_thread_summary", incompatible.Strategy);

        reopened.AppendTurn(id, "never started", "preflight failed", target,
            execution: new(target, source, null, "target-scope", Started: false, ContinuationScope: "shared"));
        Assert.Equal("native-original", ProviderHandoffPlanner.FindCheckpoint(reopened.GetThread(id)!.Turns, "target-scope", "shared")?.SessionId);
        reopened.AppendTurn(id, "interrupted", "native state is uncertain", target,
            execution: new(target, source, null, "target-scope", Status: ThreadStatus.Interrupted, ContinuationScope: "shared"));
        Assert.Null(ProviderHandoffPlanner.FindCheckpoint(reopened.GetThread(id)!.Turns, "third-scope", "shared"));
        Assert.Null(ProviderHandoffPlanner.FindCheckpoint(reopened.GetThread(id)!.Turns, "source-scope", "shared"));
    }

    [Fact]
    public void PreparationLocksUntilAnAttachedCapableRuntimeOrDetachedTranscriptExists()
    {
        var codex = new ModelSelection("source", ProviderDriverKind.Codex, "model", "");
        Assert.False(ComposerProviderLock.Allows(codex, "other", codex.Driver, preparing: true));
        Assert.False(ComposerProviderLock.Allows(codex, "source", ProviderDriverKind.Claude, preparing: true));
        Assert.True(ComposerProviderLock.Allows(codex, "source", codex.Driver, preparing: true));
        Assert.True(ComposerProviderLock.Allows(codex, "other", codex.Driver));
        Assert.True(ComposerProviderLock.Allows(null, "other", codex.Driver));
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
