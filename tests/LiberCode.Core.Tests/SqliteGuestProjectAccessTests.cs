using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SqliteGuestProjectAccessTests
{
    [Fact]
    public void ProjectConsentIsScopedPersistentAndCompareAndSwap()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-guest-project-policy-");
        try
        {
            var file = Path.Combine(temp.FullName, "fixture.db");
            using var owner = new SqliteOrchestrationEngine(file);
            using var otherOwner = new SqliteOrchestrationEngine(file);
            var first = CreateScope(owner, "project-one");
            var second = CreateScope(owner, "project-two");
            owner.WriteSetting("project.location:project-one", temp.FullName);
            owner.WriteSetting("project.location:project-two", temp.FullName);
            var initial = Assert.IsType<LocalGuestProjectAccess>(otherOwner.ReadLocalGuestProjectAccess(first));
            Assert.False(initial.Enabled);
            Assert.Null(initial.Revision);
            Assert.Null(owner.TrySetLocalGuestProjectAccess(first with { ThreadId = second.ThreadId }, initial, true));
            var enabled = Assert.IsType<LocalGuestProjectAccess>(owner.TrySetLocalGuestProjectAccess(first, initial, true));
            Assert.True(enabled.Enabled);
            Assert.NotNull(enabled.Revision);
            Assert.Equal(enabled, otherOwner.ReadLocalGuestProjectAccess(first));
            Assert.False(otherOwner.ReadLocalGuestProjectAccess(second)!.Enabled); // same path is not same project identity
            var sameProject = CreateScope(owner, "project-one");
            Assert.Equal(enabled, otherOwner.ReadLocalGuestProjectAccess(sameProject));
            var pairing = new ReadOnlyDevicePairing(scope => scope == first && otherOwner.ReadLocalGuestProjectAccess(scope) == enabled);
            var challenge = pairing.Begin("guest", first)!;
            Assert.Null(pairing.Begin("guest", sameProject));
            var credential = pairing.Redeem("guest", first, challenge.Secret)!;
            Assert.True(pairing.Authorize("guest", first, credential.Secret));
            Assert.Null(otherOwner.TrySetLocalGuestProjectAccess(first, initial, false));
            var disabled = Assert.IsType<LocalGuestProjectAccess>(owner.TrySetLocalGuestProjectAccess(sameProject, enabled, false));
            Assert.False(disabled.Enabled);
            var reopened = Assert.IsType<LocalGuestProjectAccess>(otherOwner.TrySetLocalGuestProjectAccess(first, disabled, true));
            Assert.True(reopened.Enabled);
            Assert.NotEqual(enabled.Revision, reopened.Revision);
            Assert.False(pairing.Authorize("guest", first, credential.Secret)); // no authorize called during disable
            Assert.False(pairing.Authorize("guest", sameProject, credential.Secret));
            Assert.Null(pairing.Redeem("guest", first, challenge.Secret));
        }
        finally { temp.Delete(recursive: true); }
    }

    [Fact]
    public void InvalidPolicyFailsClosedAndExplicitOptInReplacesIt()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-guest-invalid-policy-");
        try
        {
            using var owner = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.db"));
            var scope = CreateScope(owner, "exact");
            owner.WriteSetting("project.location:exact", temp.FullName);
            owner.WriteSetting("guest.local-project:exact", "not-a-valid-revision:1");
            var invalid = Assert.IsType<LocalGuestProjectAccess>(owner.ReadLocalGuestProjectAccess(scope));
            Assert.False(invalid.Enabled);
            Assert.Null(invalid.Revision);
            var enabled = Assert.IsType<LocalGuestProjectAccess>(owner.TrySetLocalGuestProjectAccess(scope, invalid, true));
            Assert.True(enabled.Enabled);
            Assert.NotNull(enabled.Revision);
        }
        finally { temp.Delete(recursive: true); }
    }

    private static GuestThreadScope CreateScope(SqliteOrchestrationEngine store, string name)
    {
        var thread = store.CreateThread(name, "Same display title", "Synthetic guest", new("codex", ProviderDriverKind.Codex, "fixture", ""));
        return new(ReadOnlyDevicePairing.LocalEnvironmentId, thread.ProjectId, thread.ThreadId);
    }
}
