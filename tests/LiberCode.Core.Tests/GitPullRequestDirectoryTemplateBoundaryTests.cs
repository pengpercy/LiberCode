using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitPullRequestDirectoryTemplateBoundaryTests
{
    [Theory]
    [InlineData("direct", "fixed direct")]
    [InlineData("nested-only", "")]
    [InlineData("link-only", "")]
    [InlineData("regular-with-link-nested", "ordinary")]
    [InlineData("ambiguous", "")]
    [InlineData("blank-plus-text", "only text")]
    [InlineData("oversized", null)]
    [InlineData("nul", null)]
    [InlineData("too-many", null)]
    public async Task DirectoryFallbackIsBoundedUnambiguousAndNeverOpensWorkingTreePaths(string scenario, string? expected)
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-pr-directory-boundary-");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = budget.Token;
        var root = fixture.FullName;
        const string directory = ".github/PULL_REQUEST_TEMPLATE/";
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
            if (scenario == "direct") await FileAt(".github/pull_request_template.md", "fixed direct");
            if (scenario is "direct" or "regular-with-link-nested" or "ambiguous")
                await FileAt(directory + "one.md", "ordinary");
            if (scenario is "nested-only" or "regular-with-link-nested")
                await FileAt(directory + "nested/template.md", "NESTED DECOY");
            if (scenario == "ambiguous") await FileAt(directory + "two.txt", "other");
            if (scenario == "blank-plus-text")
            {
                await FileAt(directory + "blank.md", " \r\n ");
                await FileAt(directory + "single.TXT", "\nonly text\n");
            }
            if (scenario == "oversized") await FileAt(directory + "large.md", new string('x', 65_537));
            if (scenario == "nul") await FileAt(directory + "bad.md", "a\0b");
            if (scenario == "too-many")
                for (var i = 0; i < 9; i++) await FileAt(directory + $"{i:D2}.md", "");
            await Git("add", "--", ".");
            if (scenario is "link-only" or "regular-with-link-nested")
            {
                var blob = await ExecuteGit(["hash-object", "-w", "--stdin"], "../../INERT_DO_NOT_READ");
                await Git("update-index", "--add", "--cacheinfo", "120000," + blob + "," + directory + "escape.md");
                Assert.Contains("120000", await Git("ls-files", "--stage", "--", directory + "escape.md"));
            }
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
