using System.Text;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class GitPullRequestMixedCaseDocsTemplateTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ReadsCommittedMixedCaseDocsTemplateDespiteLargeDirectoryAndDirtyDecoy()
    {
        // Frozen gitHubChangeRequestTemplate.test.ts:127. Native draft
        // consumer is deliberately invoked at the verified checkout root.
        var fixture = Directory.CreateTempSubdirectory("libercode-pr-mixed-docs-template-");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = budget.Token;
        var root = fixture.FullName;
        const string path = "docs/PuLl_ReQuEsT_TeMpLaTe.Md";
        const string baseRef = "refs/remotes/upstream/release";
        const string committed = "committed template";
        const string dirty = "uncommitted template";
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
            await Git("config", "grep.patternType", "fixed");
            await Git("config", "color.grep", "always");
            await FileAt(path, committed);
            await FileAt("nested/README.md", "project");
            var decoyName = new string('a', 180);
            for (var index = 0; index < 600; index++)
                await FileAt($"docs/{index}-{decoyName}.md", "guide");
            await Git("add", "--", ".");
            await Commit("Base mixed case and long guide names");
            var basis = await Git("rev-parse", "HEAD");
            Assert.Equal(committed, await Git("show", basis + ":" + path));
            var listing = await Git("ls-tree", "-z", "--full-tree", basis + ":docs");
            Assert.Equal(601, listing.Split('\0', StringSplitOptions.RemoveEmptyEntries).Length);
            Assert.True(Encoding.UTF8.GetByteCount(listing) > 100_000, "the real directory metadata exceeds 100 KiB");
            Assert.Contains("100644 blob ", listing);
            Assert.Contains("\tPuLl_ReQuEsT_TeMpLaTe.Md\0", listing);
            await Git("update-ref", baseRef, basis);
            await Git("switch", "-qc", "feature");
            await Git("config", "branch.feature.t3-merge-base-ref", baseRef);
            await FileAt("feature.txt", "feature work\n");
            await Git("add", "--", "feature.txt");
            await Commit("Feature change");
            var head = await Git("rev-parse", "HEAD");
            await FileAt(path, dirty);
            var dirtyBytes = await File.ReadAllBytesAsync(Path.Combine(root, path), token);
            var refs = await Git("show-ref");
            var indexPath = await Git("rev-parse", "--path-format=absolute", "--git-path", "index");
            var indexBytes = await File.ReadAllBytesAsync(indexPath, token);
            var state = await Git("status", "--porcelain=v1", "--untracked-files=all");
            Assert.Equal("fixed", await Git("config", "--get", "grep.patternType"));
            Assert.Equal("always", await Git("config", "--get", "color.grep"));
            Assert.Equal(basis, await Git("rev-parse", baseRef));
            Assert.Equal("", await Git("remote"));
            Assert.False(File.Exists(Path.Combine(root, ".git", "FETCH_HEAD")));
            Assert.Contains("feature.txt", await Git("diff", "--name-only", basis, head, "--"));
            Assert.Equal(dirty, await File.ReadAllTextAsync(Path.Combine(root, path), token));
            Assert.Contains(path, state);

            var service = new GitWorkspaceService();
            var preview = await service.ReadConfiguredPullRequestDraftInputsAsync(root, head, token);
            await AssertUnchanged();
            Assert.NotNull(preview);
            Assert.Equal(baseRef, preview.BaseReference);
            Assert.Equal(basis, preview.BaseCommit);
            Assert.Equal(head, preview.HeadCommit);
            Assert.Equal("Feature change", preview.CommitSummary);
            Assert.Contains("feature.txt", preview.DiffSummary);
            Assert.Contains("+feature work", preview.DiffPatch);
            // Existing direct-root ownership guard must not be broadened.
            Assert.Null(await service.ReadConfiguredPullRequestDraftInputsAsync(Path.Combine(root, "nested"), head, token));
            await AssertUnchanged();
            output.WriteLine("native PR mixed-case docs preflight: exact configured committed template, 600 long committed guides, dirty decoy, existing root consumer, refs/index/files unchanged");
            if (preview.ChangeRequestTemplate == "")
                output.WriteLine("native PR mixed-case docs old outcome: valid draft returned an empty template instead of the mixed-case committed docs template");
            Assert.True(preview.ChangeRequestTemplate == committed,
                "native PR mixed-case docs red: local draft must read the committed mixed-case docs template without using dirty content or unrelated guide files");
            Assert.DoesNotContain(dirty, preview.ChangeRequestTemplate);
            await AssertUnchanged();
            output.WriteLine("native PR mixed-case docs accepted: exact committed text, unrelated guide files and dirty decoy excluded, root ownership unchanged");

            async Task AssertUnchanged()
            {
                Assert.Equal(refs, await Git("show-ref"));
                Assert.Equal(head, await Git("rev-parse", "HEAD"));
                Assert.Equal(indexBytes, await File.ReadAllBytesAsync(indexPath, token));
                Assert.Equal(dirtyBytes, await File.ReadAllBytesAsync(Path.Combine(root, path), token));
                Assert.Equal(state, await Git("status", "--porcelain=v1", "--untracked-files=all"));
                Assert.Equal("", await Git("remote"));
                Assert.False(File.Exists(Path.Combine(root, ".git", "FETCH_HEAD")));
            }
        }
        finally { fixture.Delete(recursive: true); }

        async Task FileAt(string name, string body)
        {
            var file = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, body, token);
        }

        async Task Commit(string message) => _ = await Git("-c", "user.name=Fixture", "-c",
            "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false", "commit", "-qm", message);

        async Task<string> Git(params string[] args)
        {
            var command = await ProjectMachine.Local.RunAsync(root, "git", args, token, environment: env);
            Assert.True(command.ExitCode == 0, command.StdErr);
            return command.StdOut.TrimEnd('\r', '\n');
        }
    }
}
