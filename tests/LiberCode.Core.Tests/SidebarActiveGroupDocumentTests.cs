using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarActiveGroupDocumentTests
{
    private const string Key = SidebarActiveGroupDocument.Key;

    [Fact]
    public void DisabledModeAndOldPopupNeverWriteAndCurrentMembershipPersistsAcrossOpenEngines()
    {
        var folder = Directory.CreateTempSubdirectory("lc-sidebar-active-groups-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.db");
            using var owner = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "local-fixture", "");
            var first = owner.CreateThread("p1", "Fixture", "First", selection);
            var second = owner.CreateThread("p1", "Fixture", "Second", selection);
            var differentProject = owner.CreateThread("p2", "Fixture", "Other", selection);
            owner.WriteComposerDraft(first.ThreadId, "unsent, unchanged");
            owner.WriteSetting("unrelated", "keep");
            Assert.False(Apply(owner, raw => SidebarActiveGroupDocument.Move(raw, Guid.Empty, "p1",
                first.ThreadId, null, "Review", null)));
            Assert.Null(owner.ReadSetting(Key));

            Assert.True(Apply(owner, raw => SidebarActiveGroupDocument.SetEnabled(raw, Guid.Empty, true)));
            var enabled = Read(peer);
            Assert.True(Apply(owner, raw => SidebarActiveGroupDocument.Move(raw, enabled.Revision, "p1",
                first.ThreadId, null, "  Cafe\u0301  ", null)));
            var created = Read(peer);
            var group = Assert.Single(Assert.Single(created.Projects).Groups);
            Assert.Equal("Café", group.Name);
            Assert.True(Apply(peer, raw => SidebarActiveGroupDocument.Move(raw, created.Revision, "p1",
                second.ThreadId, null, "CAFÉ", null)));
            var joined = Read(owner);
            Assert.Single(Assert.Single(joined.Projects).Groups);
            Assert.Equal(2, Assert.Single(joined.Projects).Members.Length);
            Assert.False(Apply(peer, raw => SidebarActiveGroupDocument.Move(raw, joined.Revision, "p2",
                differentProject.ThreadId, null, null, group.Id)));
            Assert.False(Apply(peer, raw => SidebarActiveGroupDocument.Move(raw, joined.Revision, "p2",
                first.ThreadId, null, "Foreign", null)));

            Assert.True(Apply(peer, raw => SidebarActiveGroupDocument.SetEnabled(raw, joined.Revision, false)));
            var disabled = Read(owner);
            var offBytes = owner.ReadSetting(Key);
            Assert.False(Apply(owner, raw => SidebarActiveGroupDocument.Move(raw, disabled.Revision, "p1",
                first.ThreadId, group.Id, null, null)));
            Assert.Equal(offBytes, owner.ReadSetting(Key));
            Assert.True(Apply(owner, raw => SidebarActiveGroupDocument.SetEnabled(raw, disabled.Revision, true)));
            Assert.False(Apply(peer, raw => SidebarActiveGroupDocument.Move(raw, joined.Revision, "p1",
                first.ThreadId, group.Id, null, null)));
            var current = Read(peer);
            Assert.True(Apply(peer, raw => SidebarActiveGroupDocument.Move(raw, current.Revision, "p1",
                first.ThreadId, group.Id, null, null)));

            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var project = Assert.Single(Read(reopened).Projects);
            Assert.Equal("p1", project.ProjectId);
            Assert.Equal(group, Assert.Single(project.Groups));
            Assert.Equal(new SidebarActiveGroupMember(second.ThreadId, group.Id), Assert.Single(project.Members));
            Assert.Equal("p1", reopened.GetThread(first.ThreadId)!.ProjectId);
            Assert.Equal("p2", reopened.GetThread(differentProject.ThreadId)!.ProjectId);
            Assert.Equal("unsent, unchanged", reopened.ReadComposerDraft(first.ThreadId));
            Assert.Equal("keep", reopened.ReadSetting("unrelated"));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task CompetingVisibleMembershipWritesFromTwoOwnersAdmitOnlyTheFirstRevision()
    {
        var folder = Directory.CreateTempSubdirectory("lc-sidebar-active-group-concurrency-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.db");
            using var first = new SqliteOrchestrationEngine(path);
            using var second = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Assert.True(Apply(first, raw => SidebarActiveGroupDocument.SetEnabled(raw, Guid.Empty, true)));
            var initial = Read(second);
            Assert.True(Apply(first, raw => SidebarActiveGroupDocument.Move(raw, initial.Revision, "project", "thread",
                null, "Before", null)));
            var existing = Read(second);
            var old = Assert.Single(Assert.Single(existing.Projects).Groups).Id;
            using var start = new Barrier(2);
            var destinations = await Task.WhenAll(
                Task.Run(() => Attempt(first, "After")),
                Task.Run(() => Attempt(second, null))).WaitAsync(TimeSpan.FromSeconds(12));
            Assert.Single(destinations, result => result);
            var saved = Read(second);
            if (destinations[0])
            {
                var project = Assert.Single(saved.Projects);
                Assert.Equal("After", Assert.Single(project.Groups).Name);
                Assert.Single(project.Members);
            }
            else Assert.Empty(saved.Projects);

            bool Attempt(SqliteOrchestrationEngine engine, string? name)
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(5)));
                return Apply(engine, raw => SidebarActiveGroupDocument.Move(raw, existing.Revision, "project", "thread",
                    old, name, null));
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void RenamePreservesGroupIdentityAndMembersAndRejectsAStalePeer()
    {
        var folder = Directory.CreateTempSubdirectory("lc-sidebar-active-group-rename-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.db");
            using var owner = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Assert.True(Apply(owner, raw => SidebarActiveGroupDocument.SetEnabled(raw, Guid.Empty, true)));
            Add("p1", "one", "Café");
            Add("p1", "two", "CAFÉ");
            Add("p1", "other", "Separate");
            Add("p2", "another-project", "Release");
            var before = Read(peer);
            var project = before.Projects.Single(x => x.ProjectId == "p1");
            var group = project.Groups.Single(x => x.Name == "Café");
            var sibling = project.Groups.Single(x => x.Name == "Separate");
            const string foldKey = "sidebar.active-conversation-group-folds.v1";
            owner.WriteSetting(foldKey, "unrelated fold preference stays exact");
            Assert.False(Apply(owner, raw => SidebarActiveGroupDocument.Rename(raw, before.Revision, "p2", group.Id, "Wrong project")));
            Assert.False(Apply(owner, raw => SidebarActiveGroupDocument.Rename(raw, before.Revision, "p1", group.Id, "  ")));
            Assert.False(Apply(owner, raw => SidebarActiveGroupDocument.Rename(raw, before.Revision, "p1", group.Id, " Cafe\u0301 ")));
            Assert.False(Apply(owner, raw => SidebarActiveGroupDocument.Rename(raw, before.Revision, "p1", sibling.Id, "CAFÉ")));
            Assert.True(Apply(owner, raw => SidebarActiveGroupDocument.Rename(raw, before.Revision, "p1", group.Id, " café ")));
            Assert.False(Apply(peer, raw => SidebarActiveGroupDocument.Rename(raw, before.Revision, "p1", group.Id, "Stale")));
            var caseChanged = Read(peer);
            Assert.Equal("café", caseChanged.Projects.Single(x => x.ProjectId == "p1").Groups.Single(g => g.Id == group.Id).Name);
            Assert.True(Apply(peer, raw => SidebarActiveGroupDocument.Rename(raw, caseChanged.Revision, "p1", group.Id, " Release ")));
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var after = Read(reopened);
            var p1 = after.Projects.Single(x => x.ProjectId == "p1");
            Assert.Equal(new SidebarActiveGroup(group.Id, "Release"), p1.Groups.Single(g => g.Id == group.Id));
            Assert.Equal(sibling, p1.Groups.Single(g => g.Id == sibling.Id));
            Assert.Equal(project.Members, p1.Members);
            var p2 = after.Projects.Single(x => x.ProjectId == "p2");
            Assert.Equal(before.Projects.Single(x => x.ProjectId == "p2").Groups, p2.Groups);
            Assert.Equal(before.Projects.Single(x => x.ProjectId == "p2").Members, p2.Members);
            Assert.Equal("unrelated fold preference stays exact", reopened.ReadSetting(foldKey));

            void Add(string projectId, string threadId, string label)
            {
                var state = Read(owner);
                Assert.True(Apply(owner, raw => SidebarActiveGroupDocument.Move(raw, state.Revision,
                    projectId, threadId, null, label, null)));
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void DissolveRequiresTheCurrentExactGroupAndDoesNotDeleteAnyConversation()
    {
        var folder = Directory.CreateTempSubdirectory("lc-sidebar-active-group-dissolve-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.db");
            using var owner = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "local-fixture", "");
            var visible = owner.CreateThread("p1", "Fixture", "First member", selection);
            var hidden = owner.CreateThread("p1", "Fixture", "Hidden member", selection);
            var late = owner.CreateThread("p1", "Fixture", "New member", selection);
            var sameNameOtherProject = owner.CreateThread("p2", "Fixture", "Another project", selection);
            owner.WriteThreadUiStates([new(hidden.ThreadId, new(false, true, true, null, true, 19, null, null))]);
            owner.WriteComposerDraft(hidden.ThreadId, "Keep this unrelated draft");
            var activityBefore = owner.ReadThreadUiStates().OrderBy(pair => pair.Key).ToArray();
            Assert.True(Apply(owner, raw => SidebarActiveGroupDocument.SetEnabled(raw, Guid.Empty, true)));
            Add(visible.ProjectId, visible.ThreadId, "Review");
            Add(hidden.ProjectId, hidden.ThreadId, "Review");
            Add(sameNameOtherProject.ProjectId, sameNameOtherProject.ThreadId, "Review");
            var before = Read(owner);
            var group = Assert.Single(before.Projects.Single(x => x.ProjectId == "p1").Groups);
            Assert.False(Apply(peer, raw => SidebarActiveGroupDocument.Dissolve(raw, before.Revision, "p2", group.Id)));

            Add(late.ProjectId, late.ThreadId, "Review");
            var currentRaw = owner.ReadSetting(Key);
            Assert.False(Apply(peer, raw => SidebarActiveGroupDocument.Dissolve(raw, before.Revision, "p1", group.Id)));
            Assert.Equal(currentRaw, owner.ReadSetting(Key));
            var updated = Read(peer);
            Assert.True(Apply(peer, raw => SidebarActiveGroupDocument.Dissolve(raw, updated.Revision, "p1", group.Id)));
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var remaining = Assert.Single(Read(reopened).Projects);
            Assert.Equal("p2", remaining.ProjectId);
            Assert.Equal(sameNameOtherProject.ThreadId, Assert.Single(remaining.Members).ThreadId);
            Assert.Equal("Review", Assert.Single(remaining.Groups).Name);
            Assert.Equal(activityBefore, reopened.ReadThreadUiStates().OrderBy(pair => pair.Key).ToArray());
            Assert.Equal("Keep this unrelated draft", reopened.ReadComposerDraft(hidden.ThreadId));
            Assert.All(new[] { visible, hidden, late, sameNameOtherProject }, previous =>
                Assert.Equal(previous.ProjectId, reopened.GetThread(previous.ThreadId)!.ProjectId));

            void Add(string projectId, string threadId, string name)
            {
                var snap = Read(owner);
                Assert.True(Apply(owner, raw => SidebarActiveGroupDocument.Move(raw, snap.Revision,
                    projectId, threadId, null, name, null)));
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"Version\":1,\"Version\":1,\"Revision\":\"b21fb7e8-11e2-455d-bc3a-6973792ecdc0\",\"Enabled\":false,\"Projects\":[]}")]
    [InlineData("{\"Version\":9,\"Revision\":\"b21fb7e8-11e2-455d-bc3a-6973792ecdc0\",\"Enabled\":true,\"Projects\":[]}")]
    public void InvalidBytesAreNotInterpretedAsAnEmptyLayout(string raw)
    {
        Assert.False(SidebarActiveGroupDocument.TryRead(raw, out _));
        Assert.Null(SidebarActiveGroupDocument.SetEnabled(raw, Guid.Empty, true));
        Assert.Null(SidebarActiveGroupDocument.Move(raw, Guid.Empty, "project", "thread", null, "New", null));
    }

    private static bool Apply(SqliteOrchestrationEngine store, Func<string?, string?> change) =>
        store.TryTransformSetting(Key, change, timeoutSeconds: 1);

    private static SidebarActiveGroupState Read(SqliteOrchestrationEngine store)
    {
        Assert.True(SidebarActiveGroupDocument.TryRead(store.ReadSetting(Key), out var state));
        return state;
    }
}
