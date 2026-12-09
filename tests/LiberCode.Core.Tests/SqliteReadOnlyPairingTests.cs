using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SqliteReadOnlyPairingTests
{
    [Fact]
    public void OnlyAnExactRegisteredUnarchivedLocalProjectAndThreadHaveAnIdentity()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-pairing-registry-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "routes.db"));
            var thread = store.CreateThread("fixture-project", "Fixture", "Share test", new("codex", ProviderDriverKind.Codex, "fixture-model", ""));
            var scope = new GuestThreadScope(ReadOnlyDevicePairing.LocalEnvironmentId, thread.ProjectId, thread.ThreadId);
            Assert.Null(store.ReadRegisteredLocalGuestRoute(scope));
            const string key = "project.location:fixture-project";
            store.WriteSetting(key, "relative/checkout");
            Assert.Null(store.ReadRegisteredLocalGuestRoute(scope));
            store.WriteSetting(key, temp.FullName);
            Assert.Equal(temp.FullName, store.ReadRegisteredLocalGuestRoute(scope));
            Assert.Null(store.ReadRegisteredLocalGuestRoute(scope with { EnvironmentId = "remote" }));
            Assert.Null(store.ReadRegisteredLocalGuestRoute(scope with { ProjectId = "other-project" }));
            Assert.Null(store.ReadRegisteredLocalGuestRoute(scope with { ThreadId = "other-thread" }));
            var config = ProjectConfiguration.SettingKey(scope.ProjectId);
            store.WriteSetting(config, "malformed");
            Assert.Null(store.ReadRegisteredLocalGuestRoute(scope));
            store.WriteSetting(config, new ProjectConfiguration { RemoteHost = "fixture.invalid" }.Serialize());
            Assert.Null(store.ReadRegisteredLocalGuestRoute(scope));
            store.WriteSetting(config, new ProjectConfiguration { Archived = true }.Serialize());
            Assert.Null(store.ReadRegisteredLocalGuestRoute(scope));
            store.WriteSetting(config, new ProjectConfiguration().Serialize());
            Assert.Equal(temp.FullName, store.ReadRegisteredLocalGuestRoute(scope));
            store.WriteThreadUiStates(new Dictionary<string, ThreadUiState>
            {
                [scope.ThreadId] = new(false, false, true, null, false, null, null, null)
            });
            Assert.Null(store.ReadRegisteredLocalGuestRoute(scope));
            store.DeleteThread(scope.ThreadId);
            Assert.Null(store.ReadRegisteredLocalGuestRoute(scope));
        }
        finally { temp.Delete(recursive: true); }
    }
}
