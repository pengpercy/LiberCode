using System.Globalization;
using System.Text;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitRefSnapshotTests
{
    [Fact]
    public async Task RealShallowPackedAndDetachedRefsRefreshExactReadOnlySnapshots()
    {
        const string git = "/usr/bin/git";
        if (!OperatingSystem.IsLinux() || !File.Exists(git)) return;
        var fixture = Directory.CreateTempSubdirectory("libercode-ref-snapshot-");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = budget.Token;
        var env = new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_OPTIONAL_LOCKS"] = "0",
            ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_TERMINAL_PROMPT"] = "0" };
        var service = new GitWorkspaceService(ProjectMachine.Local);
        try
        {
            var bare = fixture.CreateSubdirectory("bare").FullName;
            var root = fixture.CreateSubdirectory("primary").FullName;
            var updater = fixture.CreateSubdirectory("update").FullName;
            var remote = new Uri(bare).AbsoluteUri;
            await Git(bare, "init", "--bare", "-qb", "main");
            await Git(root, "init", "-qb", "main");
            await CommitFile(root, "readme.txt", "first\n", "first");
            await CommitFile(root, "readme.txt", "second\n", "second");
            await Git(root, "remote", "add", "origin", remote);
            await Git(root, "push", "-qu", "origin", "main");
            await Git(root, "fetch", "origin");
            var initial = await Observe(root);
            await Git(root, "fetch", "origin");
            Assert.Equal(initial, await Observe(root));

            await Git(root, "branch", "same-commit");
            var attached = await Observe(root);
            var sameRefs = await Git(root, "show-ref", "--head");
            await Git(root, "switch", "same-commit");
            Assert.Equal(sameRefs, await Git(root, "show-ref", "--head"));
            var sibling = await Observe(root);
            Assert.NotEqual(attached.InputStamp, sibling.InputStamp);
            Assert.Equal("refs/heads/same-commit", sibling.HeadRef);
            await Git(root, "switch", "--detach");
            Assert.Equal(sameRefs, await Git(root, "show-ref", "--head"));
            var firstDetached = await Observe(root);
            Assert.Null(firstDetached.HeadRef);
            Assert.NotEqual(attached.InputStamp, firstDetached.InputStamp);
            Assert.NotEqual(sibling.InputStamp, firstDetached.InputStamp);
            Assert.Equal(firstDetached, await Observe(root));
            await Git(root, "switch", "main");
            Assert.Equal(attached, await Observe(root));
            await Git(root, "branch", "-d", "same-commit");
            Assert.Equal(initial, await Observe(root));

            await Git(updater, "clone", "-q", "--", remote, ".");
            await CommitFile(updater, "remote.txt", "remote\n", "remote advance");
            await Git(updater, "push", "-q", "origin", "main");
            Assert.Equal(initial, await Observe(root));
            await Git(root, "fetch", "origin");
            var fetched = await Observe(root);
            Assert.NotEqual(initial.InputStamp, fetched.InputStamp);

            var shallow = fixture.CreateSubdirectory("shallow").FullName;
            var linked = Path.Combine(fixture.FullName, "shallow-linked");
            await Git(shallow, "clone", "-q", "--depth=1", "--", remote, ".");
            Assert.Equal("true", await Git(shallow, "rev-parse", "--is-shallow-repository"));
            var beforeRegistration = await Observe(shallow);
            var unchangedRegistrationRefs = await Git(shallow, "show-ref", "--head");
            await Git(shallow, "worktree", "add", "--detach", linked);
            Assert.Equal(unchangedRegistrationRefs, await Git(shallow, "show-ref", "--head"));
            Assert.NotEqual(beforeRegistration.RefsGeneration, (await Observe(shallow)).RefsGeneration);
            var shallowRefs = await Git(shallow, "show-ref", "--head");
            var linkedRefs = await Git(linked, "show-ref", "--head");
            var shallowBefore = await Observe(shallow);
            var linkedBefore = await Observe(linked);
            var shallowPoll = await Poll(shallow);
            var linkedPoll = await Poll(linked);
            await Git(shallow, "fetch", "--unshallow", "origin");
            Assert.Equal(shallowRefs, await Git(shallow, "show-ref", "--head"));
            Assert.Equal(linkedRefs, await Git(linked, "show-ref", "--head"));
            Assert.NotEqual(shallowBefore.InputStamp, (await Observe(shallow)).InputStamp);
            Assert.NotEqual(linkedBefore.InputStamp, (await Observe(linked)).InputStamp);
            Assert.NotEqual(shallowPoll.InputStamp, (await Poll(shallow)).InputStamp);
            Assert.NotEqual(linkedPoll.InputStamp, (await Poll(linked)).InputStamp);

            await Git(root, "switch", "--detach", "HEAD");
            await Git(root, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                "commit", "--allow-empty", "-qm", "detached");
            var detached = await Observe(root);
            Assert.NotEqual(fetched.HeadObjectId, detached.HeadObjectId);
            var head = await Git(root, "rev-parse", "HEAD");
            var updates = new StringBuilder();
            for (var i = 0; i < 16_000; i++)
                updates.Append("create refs/heads/snapshot-").Append(i.ToString("D5", CultureInfo.InvariantCulture)).Append(' ').Append(head).Append('\n');
            var bulk = await ProjectMachine.Local.RunAsync(root, git, ["update-ref", "--stdin"], token,
                input: updates.ToString(), environment: env);
            Assert.True(bulk.ExitCode == 0, bulk.StdErr);
            await Git(root, "pack-refs", "--all");
            var large = await Observe(root);
            Assert.True(large.RefBytes > 1_000_000);
            Assert.NotEqual(detached.InputStamp, large.InputStamp);
            Assert.Equal(large, await Observe(root));
            await Git(root, "update-ref", "refs/heads/snapshot-00000", "HEAD~1");
            Assert.NotEqual(large.InputStamp, (await Observe(root)).InputStamp);
            Assert.Null(await service.ReadRefSnapshotAsync(fixture.CreateSubdirectory("non-repo").FullName, token));
        }
        finally { fixture.Delete(recursive: true); }

        async Task<GitRefSnapshot> Observe(string cwd) => await service.ReadRefSnapshotAsync(cwd, token)
            ?? throw new InvalidOperationException("Expected the exact local ref observation.");
        async Task<GitRefStatusPoll> Poll(string cwd) => await service.ReadRefStatusPollAsync(cwd, token)
            ?? throw new InvalidOperationException("Expected an exact local status poll.");
        async Task<string> Git(string cwd, params string[] args)
        {
            var result = await ProjectMachine.Local.RunAsync(cwd, git, args, token, environment: env);
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
        async Task CommitFile(string cwd, string relative, string content, string message)
        {
            await File.WriteAllTextAsync(Path.Combine(cwd, relative), content, token);
            await Git(cwd, "add", "--", relative);
            await Git(cwd, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                "commit", "-qm", message);
        }
    }
}
