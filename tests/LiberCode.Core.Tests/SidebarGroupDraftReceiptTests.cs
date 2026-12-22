using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarGroupDraftReceiptTests
{
    [Fact]
    public void ExactGroupDraftClaimWritesMembershipAndReceiptTogether()
    {
        using var fixture = new Fixture();
        var (first, peer) = (fixture.First, fixture.Peer);
        var a = fixture.AddGroup("Launch");
        var b = fixture.AddGroup("Follow-up");
        first.WriteProjectComposerDraft(Fixture.Project, "Independent ordinary draft", previousRevision: null);
        Assert.True(fixture.Write(first, a, "First text", null, out var original));
        Assert.True(fixture.Write(first, b, "Different text", null, out var other));
        Assert.Equal("First text", fixture.Read(peer, a)!.Body);
        Assert.Equal("Different text", fixture.Read(peer, b)!.Body);

        Assert.True(fixture.Write(peer, a, "Superseded text", original!.Revision, out var intermediate));
        Assert.True(fixture.Write(peer, a, "First text", intermediate!.Revision, out var current));
        Assert.False(fixture.Write(first, a, "Old editor", original.Revision, out _));
        Assert.Equal("First text", fixture.Read(peer, a)!.Body);
        var beforeRename = fixture.Groups(first);
        Assert.True(first.TryTransformSetting(SidebarActiveGroupDocument.Key, raw =>
            SidebarActiveGroupDocument.Rename(raw, beforeRename.Revision, Fixture.Project, a, "Launch renamed")));
        Assert.Equal(current, fixture.Read(peer, a));

        var prompt = fixture.Prompt("First text");
        Assert.Null(fixture.Submit(first, a, prompt with { RuntimeCeiling = RuntimeMode.FullAccess }, "First text", current!.Revision));
        Assert.Null(fixture.Submit(first, a, prompt, "First text", original.Revision));
        Assert.Null(fixture.Submit(first, a, prompt with { Text = "Wrong body" }, "First text", current!.Revision));
        Assert.Empty(peer.ReadComposerQueue());
        Assert.Equal(2, peer.ListThreads().Count);
        var created = Assert.IsType<ThreadRecord>(fixture.Submit(first, a, prompt, "First text", current.Revision));
        var group = fixture.Groups(peer).Projects.Single();
        Assert.Equal("Launch renamed", group.Groups.Single(item => item.Id == a).Name);
        Assert.Equal(a, group.Members.Single(item => item.ThreadId == created.ThreadId).GroupId);
        var queued = Assert.Single(peer.ReadComposerQueue());
        Assert.Equal(fixture.Location, queued.RequiredLocalCheckout);
        Assert.True(queued.SuppressStagedComposerModel);
        Assert.False(peer.MoveComposerPromptToDraft(queued with { RequiredLocalCheckout = null }, null));
        Assert.False(peer.TryEditComposerPromptText(queued, "/commands"));
        Assert.Null(peer.ReadComposerDraft(created.ThreadId));
        Assert.Equal((prompt.Id, created.ThreadId, "First text", false), (queued.Id, queued.ThreadId, queued.Text, queued.Claimed));
        Assert.Equal("", fixture.Read(peer, a)!.Body);
        Assert.NotEqual(current.Revision, fixture.Read(peer, a)!.Revision);
        Assert.Equal(other, fixture.Read(peer, b));
        Assert.Equal("Independent ordinary draft", peer.ReadProjectComposerDraft(Fixture.Project)?.Body);

        var document = peer.ReadSetting(SidebarActiveGroupDocument.Key);
        Assert.Null(fixture.Submit(peer, b, prompt with { Text = "Different text" }, "Different text", other!.Revision));
        Assert.Equal(3, first.ListThreads().Count);
        Assert.Single(first.ReadComposerQueue());
        Assert.Equal(document, first.ReadSetting(SidebarActiveGroupDocument.Key));
        Assert.Equal(other, fixture.Read(first, b));
    }

    [Fact]
    public void EmptyRevisionAndDissolvedGroupRejectOldEditorsWithoutDroppingStoredText()
    {
        using var fixture = new Fixture();
        var (first, peer) = (fixture.First, fixture.Peer);
        var key = fixture.AddGroup("Launch");
        Assert.True(fixture.Write(first, key, "Some text", null, out var old));
        Assert.True(fixture.Write(peer, key, "", old!.Revision, out var empty));
        Assert.False(fixture.Write(first, key, "Writer that saw no draft", null, out _));
        Assert.True(fixture.Write(first, key, "Recover this edit", empty!.Revision, out var saved));
        var state = fixture.Groups(peer);
        Assert.True(peer.TryTransformSetting(SidebarActiveGroupDocument.Key, raw =>
            SidebarActiveGroupDocument.Dissolve(raw, state.Revision, Fixture.Project, key)));
        var replacement = fixture.AddGroup("Launch");
        Assert.NotEqual(key, replacement);
        Assert.Null(fixture.Read(first, replacement));
        Assert.Equal(saved, fixture.Read(peer, key));
        Assert.True(peer.HasSavedSidebarGroupDraft(Fixture.Project, fixture.Location));
        Assert.Equal(saved, Assert.Single(peer.ReadSavedSidebarGroupDrafts(Fixture.Project, fixture.Location)));
        Assert.False(peer.TryReadActiveSidebarGroupDraft(Fixture.Project, key, fixture.Location, out _));
        Assert.False(fixture.Write(first, key, "Does not overwrite", saved!.Revision, out _));
        Assert.Null(fixture.Submit(first, key, fixture.Prompt(saved.Body), saved.Body, saved.Revision));
        Assert.Null(first.ReadSidebarGroupDraft(Fixture.Project, key, fixture.Location + "/different"));
        Assert.Empty(first.ReadComposerQueue());
        Assert.Equal(2, first.ListThreads().Count);
    }

    [Fact]
    public void MovingCheckoutCannotReadOrSendPriorCheckoutDraftAndDeletionIsExact()
    {
        using var fixture = new Fixture();
        var (first, peer) = (fixture.First, fixture.Peer);
        var group = fixture.AddGroup("Launch");
        Assert.True(fixture.Write(first, group, "Old checkout text", null, out var saved));
        const string differentProject = Fixture.Project + "-different";
        var neighbor = SqliteOrchestrationEngine.SidebarGroupDraftPrefix(differentProject) + "retained";
        peer.WriteSetting(neighbor, "neighbor value");
        var newRoot = Path.Combine(fixture.Location, "new");
        Directory.CreateDirectory(newRoot);
        peer.WriteSetting("project.location:" + Fixture.Project, newRoot);

        Assert.Null(first.ReadSidebarGroupDraft(Fixture.Project, group, newRoot));
        Assert.Empty(first.ReadSavedSidebarGroupDrafts(Fixture.Project, newRoot));
        Assert.Null(first.TryCreateThreadAndQueueSidebarGroupDraft(fixture.Prompt(saved!.Body), Fixture.Project, group,
            newRoot, "Fixture", "Move", saved.Body, saved.Revision, RuntimeMode.ApprovalRequired, InteractionMode.Default));
        Assert.Empty(first.ReadComposerQueue());
        peer.WriteSetting("project.location:" + Fixture.Project, fixture.Location);
        Assert.Equal(saved, Assert.Single(first.ReadSavedSidebarGroupDrafts(Fixture.Project, fixture.Location)));

        first.DeleteProject(Fixture.Project);
        peer.WriteSetting("project.location:" + Fixture.Project, fixture.Location);
        Assert.Null(first.ReadSidebarGroupDraft(Fixture.Project, group, fixture.Location));
        Assert.Equal("neighbor value", first.ReadSetting(neighbor));
    }

    private sealed class Fixture : IDisposable
    {
        public const string Project = "sidebar-group-draft-fixture";
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("lc-sidebar-group-draft-");
        private static readonly ModelSelection Model = new("fixture", ProviderDriverKind.Codex, "fixture-model", "");
        public string Location => _root.FullName;
        public SqliteOrchestrationEngine First { get; }
        public SqliteOrchestrationEngine Peer { get; }

        public Fixture()
        {
            var db = Path.Combine(Location, "fixture.sqlite");
            First = new(db);
            Peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            First.WriteSetting("project.location:" + Project, Location);
            Assert.True(First.TryTransformSetting(SidebarActiveGroupDocument.Key, raw =>
                SidebarActiveGroupDocument.SetEnabled(raw, Guid.Empty, true)));
        }

        public Guid AddGroup(string name)
        {
            var witness = First.CreateThread(Project, "Fixture", "Existing " + name, Model);
            var revision = Groups(First).Revision;
            Assert.True(First.TryTransformSetting(SidebarActiveGroupDocument.Key, raw => SidebarActiveGroupDocument.Move(
                raw, revision, Project, witness.ThreadId, null, name, null)));
            return Groups(First).Projects.Single().Groups.Single(group => group.Name == name).Id;
        }

        public SidebarActiveGroupState Groups(SqliteOrchestrationEngine store)
        {
            Assert.True(SidebarActiveGroupDocument.TryRead(store.ReadSetting(SidebarActiveGroupDocument.Key), out var state));
            return state;
        }

        public bool Write(SqliteOrchestrationEngine store, Guid group, string body, Guid? revision, out SidebarGroupDraft? saved) =>
            store.TryWriteSidebarGroupDraft(Project, group, Location, body, revision, out saved);
        public SidebarGroupDraft? Read(SqliteOrchestrationEngine store, Guid group) =>
            store.ReadSidebarGroupDraft(Project, group, Location);
        public StoredComposerPrompt Prompt(string text) => new(Guid.NewGuid(), "", text, Model, RuntimeMode.ApprovalRequired,
            InteractionMode.Default, 1) { RequiredLocalCheckout = Location };
        public ThreadRecord? Submit(SqliteOrchestrationEngine store, Guid group, StoredComposerPrompt prompt, string body, Guid revision) =>
            store.TryCreateThreadAndQueueSidebarGroupDraft(prompt, Project, group, Location, "Fixture", "Grouped title",
                body, revision, RuntimeMode.ApprovalRequired, InteractionMode.Default);

        public void Dispose()
        {
            Peer.Dispose();
            First.Dispose();
            _root.Delete(recursive: true);
        }
    }
}
