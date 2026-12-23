using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitPullRequestRootTemplateBoundaryTests
{
    [Theory]
    [InlineData("direct-precedence", "fixed direct")]
    [InlineData("direct-nul", null)]
    [InlineData("direct-tree", null)]
    [InlineData("root-link", null)]
    [InlineData("root-tree", null)]
    [InlineData("root-missing", null)]
    [InlineData("root-oversized", null)]
    [InlineData("root-nul", null)]
    [InlineData("root-invalid-utf8", null)]
    [InlineData("oversized-link-ignored", "safe root")]
    public async Task FixedLinkFallbackOnlyReadsBoundedOrdinaryRootBlob(string scenario, string? expected)
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-pr-root-boundary-");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = budget.Token;
        var root = fixture.FullName;
        const string direct = ".github/pull_request_template.md";
        const string rootTemplate = "pull_request_template.md";
        const string baseRef = "refs/remotes/upstream/release";
        var env = new Dictionary<string, string>
        {
            ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
            ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_NO_LAZY_FETCH"] = "1", ["GIT_NO_REPLACE_OBJECTS"] = "1"
        };
        try
        {
            await Git("init", "-qb", "main", "--template=");
            // Represent an escaping link as a committed mode-120000 blob, never
            // create or follow a real symlink on any desktop platform.
            await Git("config", "core.symlinks", "false");
            await FileAt("base.txt", "base\n");
            if (scenario == "direct-precedence") await FileAt(direct, "fixed direct");
            if (scenario == "direct-nul") await FileAt(direct, "a\0b");
            if (scenario == "direct-tree") await FileAt(direct + "/nested.md", "not direct");
            if (scenario is "direct-precedence" or "direct-nul" or "direct-tree" or "oversized-link-ignored")
                await FileAt(rootTemplate, "safe root");
            if (scenario == "root-tree") await FileAt(rootTemplate + "/nested.md", "not root");
            if (scenario == "root-oversized") await FileAt(rootTemplate, new string('x', 65_537));
            if (scenario == "root-nul") await FileAt(rootTemplate, "a\0b");
            if (scenario == "root-invalid-utf8")
                await File.WriteAllBytesAsync(Path.Combine(root, rootTemplate), [0xff, 0xfe, 0x80], token);
            // Directory templates must not bypass an invalid root entry or a direct tree.
            await FileAt(".github/PULL_REQUEST_TEMPLATE/decoy.md", "DIRECTORY DECOY");
            await Git("add", "--", ".");
            if (scenario is not ("direct-precedence" or "direct-nul" or "direct-tree"))
                await StageLink(direct, scenario == "oversized-link-ignored" ? new string('x', 65_537) : "../../INERT_TARGET");
            if (scenario == "root-link") await StageLink(rootTemplate, "../INERT_ROOT_TARGET");
            await Commit("Base templates");
            var basis = await Git("rev-parse", "HEAD");
            await Git("update-ref", baseRef, basis);
            await Git("switch", "-qc", "feature");
            await Git("config", "branch.feature.t3-merge-base-ref", baseRef);
            await FileAt("feature.txt", "feature change\n");
            // Stage only the ordinary feature; never normalise the base's
            // synthetic link entry into a worktree file.
            await Git("add", "--", "feature.txt");
            await Commit("Feature commit");
            var head = await Git("rev-parse", "HEAD");
            var refs = await Git("show-ref");
            var index = await Git("rev-parse", "--path-format=absolute", "--git-path", "index");
            var indexBytes = await File.ReadAllBytesAsync(index, token);
            var sourceState = await Git("status", "--porcelain=v1", "--untracked-files=all");
            var service = new GitWorkspaceService();
            var preview = await service.ReadConfiguredPullRequestDraftInputsAsync(root, head, token);
            if (expected is null) Assert.Null(preview);
            else
            {
                Assert.NotNull(preview);
                Assert.Equal(expected, preview.ChangeRequestTemplate);
                Assert.Equal(basis, preview.BaseCommit);
                Assert.Equal(head, preview.HeadCommit);
            }
            Assert.Equal(refs, await Git("show-ref"));
            Assert.Equal(head, await Git("rev-parse", "HEAD"));
            Assert.Equal(indexBytes, await File.ReadAllBytesAsync(index, token));
            Assert.Equal(sourceState, await Git("status", "--porcelain=v1", "--untracked-files=all"));
        }
        finally { fixture.Delete(recursive: true); }

        async Task StageLink(string path, string target)
        {
            var blob = await ExecuteGit(["hash-object", "-w", "--stdin"], target);
            await Git("update-index", "--add", "--cacheinfo", "120000," + blob + "," + path);
            Assert.Contains("120000", await Git("ls-files", "--stage", "--", path));
        }

        async Task FileAt(string name, string body)
        {
            var path = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, body, token);
        }
        async Task Commit(string message) => _ = await Git("-c", "user.name=Fixture", "-c",
            "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false", "commit", "-qm", message);
        Task<string> Git(params string[] args) => ExecuteGit(args);
        async Task<string> ExecuteGit(string[] args, string? input = null)
        {
            var command = await ProjectMachine.Local.RunAsync(root, "git", args, token, input: input, environment: env);
            Assert.True(command.ExitCode == 0, command.StdErr);
            return command.StdOut.TrimEnd('\r', '\n');
        }
    }
}
