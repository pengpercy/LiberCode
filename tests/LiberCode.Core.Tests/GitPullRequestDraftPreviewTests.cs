using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitPullRequestDraftPreviewTests
{
    [Fact]
    public async Task LocalDraftUsesExactSelectedRemoteBaseAndCommittedTemplateWithoutWritingGitState()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-pr-draft-base-");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = budget.Token;
        var root = fixture.CreateSubdirectory("root").FullName;
        var linked = Path.Combine(fixture.FullName, "feature checkout");
        const string template = ".github/pull_request_template.md", topic = "feature/from-upstream";
        var env = new Dictionary<string, string>
        {
            ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
            ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_TERMINAL_PROMPT"] = "0"
        };
        try
        {
            await Git(root, "init", "-qb", "main");
            await FileAt(root, "base.txt", "common\n");
            await Commit(root, "Common ancestor");

            await Git(root, "switch", "-qc", "fork-release");
            await FileAt(root, "fork.txt", "fork-only work\n");
            await FileAt(root, template, "Fork template\n");
            await Commit(root, "Fork release commit");
            var fork = await Git(root, "rev-parse", "HEAD");
            await Git(root, "update-ref", "refs/remotes/origin/release", fork);
            await Git(root, "branch", "upstream/release", fork); // A same-spelled local shadow.

            await Git(root, "switch", "-qc", "stable", "main");
            await FileAt(root, "upstream.txt", "upstream-only work\n");
            await FileAt(root, template, "Upstream template\n");
            await Commit(root, "Upstream release commit");
            var basis = await Git(root, "rev-parse", "HEAD");
            await Git(root, "update-ref", "refs/remotes/upstream/release", basis);

            await Git(root, "worktree", "add", "-qb", topic, linked, basis);
            await Git(linked, "config", $"branch.{topic}.t3-merge-base-ref", "refs/remotes/upstream/release");
            await Git(linked, "config", $"branch.{topic}.t3-merge-base", "upstream/release");
            await FileAt(linked, "feature.txt", "feature work\n");
            await Commit(linked, "Feature commit");
            var head = await Git(linked, "rev-parse", "HEAD");
            await FileAt(linked, template, "UNSAVED TEMPLATE, must not be read\n");
            var refListing = await Git(root, "show-ref");
            var primaryIndex = await Git(root, "rev-parse", "--path-format=absolute", "--git-path", "index");
            var linkedIndex = await Git(linked, "rev-parse", "--path-format=absolute", "--git-path", "index");
            var primaryBytes = await File.ReadAllBytesAsync(primaryIndex, token);
            var linkedBytes = await File.ReadAllBytesAsync(linkedIndex, token);

            var git = new GitWorkspaceService();
            var observed = await git.ReadConfiguredPullRequestDraftInputsAsync(linked, head, token);
            Assert.NotNull(observed);
            Assert.Equal("refs/remotes/upstream/release", observed.BaseReference);
            Assert.Equal(basis, observed.BaseCommit);
            Assert.NotEqual(fork, observed.BaseCommit);
            Assert.Equal(head, observed.HeadCommit);
            Assert.Equal("Feature commit", observed.CommitSummary);
            Assert.Equal("feature.txt", observed.DiffSummary);
            Assert.Contains("+feature work", observed.DiffPatch);
            Assert.DoesNotContain("upstream-only work", observed.DiffPatch);
            Assert.DoesNotContain("fork-only work", observed.DiffPatch);
            Assert.Equal("Upstream template", observed.ChangeRequestTemplate.TrimEnd('\r', '\n'));
            Assert.Equal(refListing, await Git(root, "show-ref"));
            Assert.Equal(head, await Git(linked, "rev-parse", "HEAD"));
            Assert.Equal(primaryBytes, await File.ReadAllBytesAsync(primaryIndex, token));
            Assert.Equal(linkedBytes, await File.ReadAllBytesAsync(linkedIndex, token));
            Assert.Equal("UNSAVED TEMPLATE, must not be read\n", await File.ReadAllTextAsync(Path.Combine(linked, template), token));
            Assert.Null(await git.ReadConfiguredPullRequestDraftInputsAsync(linked, basis, token));

            // An unresolved configured remote must not silently fall back
            // to the local branch or the fork's valid identically named ref.
            await Git(linked, "config", $"branch.{topic}.t3-merge-base-ref", "refs/remotes/missing/release");
            Assert.Null(await git.ReadConfiguredPullRequestDraftInputsAsync(linked, head, token));
            await Git(linked, "config", "--add", $"branch.{topic}.t3-merge-base-ref", "refs/remotes/upstream/release");
            Assert.Null(await git.ReadConfiguredPullRequestDraftInputsAsync(linked, head, token));

            await Git(linked, "config", "--replace-all", $"branch.{topic}.t3-merge-base-ref", "refs/remotes/upstream/HEAD");
            await Git(root, "symbolic-ref", "refs/remotes/upstream/HEAD", "refs/remotes/upstream/release");
            Assert.Null(await git.ReadConfiguredPullRequestDraftInputsAsync(linked, head, token));

            await Git(root, "switch", "-qc", "large-template-base", basis);
            await FileAt(root, template, new string('x', 65_537));
            await Commit(root, "Oversized committed template");
            var oversizeBase = await Git(root, "rev-parse", "HEAD");
            await Git(root, "update-ref", "refs/remotes/upstream/large-template", oversizeBase);
            await Git(root, "switch", "-qc", "large-template-topic", oversizeBase);
            await Git(root, "config", "branch.large-template-topic.t3-merge-base-ref", "refs/remotes/upstream/large-template");
            await FileAt(root, "small-change.txt", "real feature content");
            await Commit(root, "Feature after oversized template");
            var oversizeHead = await Git(root, "rev-parse", "HEAD");
            Assert.Null(await git.ReadConfiguredPullRequestDraftInputsAsync(root, oversizeHead, token));
        }
        finally { fixture.Delete(recursive: true); }

        async Task FileAt(string cwd, string name, string body)
        {
            var path = Path.Combine(cwd, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, body, token);
        }
        async Task Commit(string cwd, string message)
        {
            await Git(cwd, "add", "--", ".");
            await Git(cwd, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false", "commit", "-qm", message);
        }
        async Task<string> Git(string cwd, params string[] args)
        {
            var command = await ProjectMachine.Local.RunAsync(cwd, "git", args, token, environment: env);
            Assert.True(command.ExitCode == 0, command.StdErr);
            return command.StdOut.TrimEnd('\r', '\n');
        }
    }
}
