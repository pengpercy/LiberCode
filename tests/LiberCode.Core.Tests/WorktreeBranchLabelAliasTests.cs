using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;
using Aliases = LiberCode.Core.Git.GitWorkspaceService.BranchLabelAliases;

namespace LiberCode.Core.Tests;

public sealed class WorktreeBranchLabelAliasTests
{
    [Theory]
    [InlineData("registered")]
    [InlineData("other-project")]
    [InlineData("wrong-branch")]
    [InlineData("prunable")]
    [InlineData("duplicate")]
    [InlineData("replaced")]
    [InlineData("redirected")]
    public async Task LabelEvidenceNeverMakesAnAliasAGitTarget(string scenario)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        var temp = Directory.CreateTempSubdirectory("libercode-label-alias-");
        try
        {
            var parent = temp.FullName;
            if (OperatingSystem.IsMacOS() && parent.StartsWith("/var/", StringComparison.Ordinal))
                parent = "/private" + parent;
            var root = Directory.CreateDirectory(Path.Combine(parent, "worktree")).FullName;
            var project = Directory.CreateDirectory(Path.Combine(parent, "main")).FullName;
            // This is a synthetic marker. Only the inert command below returns registrations.
            File.WriteAllText(Path.Combine(root, ".git"), "fixture");
            var link = Path.Combine(parent, "link");
            Directory.CreateSymbolicLink(link, parent);
            var alias = Path.Combine(link, "worktree");
            var evidence = Assert.IsType<Aliases>(Aliases.Capture(root, project, [alias], CancellationToken.None));
            Assert.False(ProjectMachine.Local.SamePath(root, alias));
            Assert.False(evidence.StillMatches(alias));
            Assert.False(Aliases.PointsTo(Path.Combine(link, "..", "worktree"), root));
            var calls = 0;
            var git = new GitWorkspaceService(new ProjectMachine(command: (cwd, exe, args, input, env, token) =>
            {
                Assert.Equal(root, cwd);
                Assert.Equal("git", exe);
                Assert.Equal(new[] { "worktree", "list", "--porcelain", "-z" }, args.ToArray());
                calls++;
                if (scenario == "replaced")
                {
                    Directory.Move(root, root + "-old");
                    Directory.CreateDirectory(root);
                    File.WriteAllText(Path.Combine(root, ".git"), "fixture");
                }
                var origin = scenario == "other-project" ? project + "-other" : project;
                var branch = scenario == "wrong-branch" ? "elsewhere" : "union";
                var extra = scenario == "prunable" ? "prunable stale\0" : "";
                var oid = new string('a', 40);
                var primary = $"worktree {origin}\0HEAD {oid}\0branch refs/heads/main\0\0";
                var linked = $"worktree {root}\0HEAD {oid}\0branch refs/heads/{branch}\0{extra}\0";
                return Task.FromResult((0, primary + linked + (scenario == "duplicate" ? linked : ""), ""));
            }));
            await evidence.ConfirmAsync(git, "union", CancellationToken.None);
            if (scenario == "redirected")
            {
                Directory.Delete(link);
                Directory.CreateSymbolicLink(link, project);
            }
            Assert.Equal(1, calls);
            Assert.Equal(scenario == "registered", evidence.StillMatches(alias));
            Assert.False(evidence.StillMatches(root));
            Assert.False(ProjectMachine.Local.SamePath(root, alias));
        }
        finally { temp.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("current")]
    [InlineData("branch")]
    [InlineData("path")]
    [InlineData("owner")]
    [InlineData("project")]
    [InlineData("link")]
    public void ConditionalMetadataWriteRequiresTheSameOwnerAndBothOldFields(string scenario)
    {
        var temp = Directory.CreateTempSubdirectory("libercode-label-cas-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.db"));
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "offline", "");
            var owner = store.CreateThread("project", "Fixture", "Owner", model);
            var peer = store.CreateThread(scenario == "project" ? "another" : "project", "Fixture", "Peer", model);
            var state = new ThreadUiState(true, false, false, null, false, 8,
                scenario == "branch" ? "later" : null, scenario == "path" ? "other" : "literal");
            store.WriteThreadUiStates([
                new(owner.ThreadId, new(false, false, false, null, true, null, "union", scenario == "owner" ? "moved" : "root")),
                new(peer.ThreadId, state)
            ]);
            var updated = store.TryUpdateObservedWorktreeBranch(peer.ThreadId, "literal", null, "union",
                ("project", owner.ThreadId, "root", () => scenario != "link"));
            Assert.Equal(scenario == "current", updated);
            Assert.Equal(updated ? state with { Branch = "union" } : state, store.ReadThreadUiStates()[peer.ThreadId]);
        }
        finally { temp.Delete(recursive: true); }
    }
}
