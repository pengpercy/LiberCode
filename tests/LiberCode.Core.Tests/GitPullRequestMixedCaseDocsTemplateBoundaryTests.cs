using System.Text;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitPullRequestMixedCaseDocsTemplateBoundaryTests
{
    [Theory]
    [InlineData("unrelated/guide.md", false)]
    [InlineData("unrelated.md", true)]
    public async Task MalformedUnrelatedDirectTreeEntriesRejectOtherwiseValidTemplate(string name, bool duplicate)
    {
        // Git's literal object writer permits deliberately malformed synthetic
        // tree records. Keep them in an isolated object database; never checkout
        // or materialize the malformed paths.
        var fixture = Directory.CreateTempSubdirectory("libercode-pr-malformed-docs-tree-");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = budget.Token;
        var root = Directory.CreateDirectory(Path.Combine(fixture.FullName, "repo")).FullName;
        var rawFile = Path.Combine(fixture.FullName, "fixture.tree");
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
            await Git("read-tree", "--empty");
            var blob = await ExecuteGit(["hash-object", "-w", "--stdin"], "safe template");
            using (var raw = new MemoryStream())
            {
                WriteEntry("PuLl_ReQuEsT_TeMpLaTe.Md");
                WriteEntry(name);
                if (duplicate) WriteEntry(name);
                await File.WriteAllBytesAsync(rawFile, raw.ToArray(), token);
                void WriteEntry(string entry)
                {
                    raw.Write(Encoding.ASCII.GetBytes("100644 " + entry + "\0"));
                    raw.Write(Convert.FromHexString(blob));
                }
            }
            var docs = await Git("hash-object", "--literally", "-t", "tree", "-w", "--", rawFile);
            var records = await Git("ls-tree", "-z", "--full-tree", docs);
            Assert.Contains("\tPuLl_ReQuEsT_TeMpLaTe.Md\0", records);
            Assert.Equal(duplicate ? 2 : 1,
                records.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                    .Count(record => record.EndsWith("\t" + name, StringComparison.Ordinal)));
            var baseTree = await ExecuteGit(["mktree"], "040000 tree " + docs + "\tdocs\n");
            var basis = await Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "commit-tree", baseTree, "-m", "Synthetic base");
            var headTree = await ExecuteGit(["mktree"], "040000 tree " + docs + "\tdocs\n100644 blob " + blob + "\tfeature.txt\n");
            var head = await Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "commit-tree", headTree, "-p", basis, "-m", "Synthetic feature");
            await Git("update-ref", baseRef, basis);
            await Git("update-ref", "refs/heads/feature", head);
            await Git("symbolic-ref", "HEAD", "refs/heads/feature");
            await Git("config", "branch.feature.t3-merge-base-ref", baseRef);
            Assert.Equal("feature.txt", await Git("diff", "--name-only", basis, head, "--"));
            var refs = await Git("show-ref");
            var index = await Git("rev-parse", "--path-format=absolute", "--git-path", "index");
            var indexBytes = await File.ReadAllBytesAsync(index, token);
            var status = await Git("status", "--porcelain=v1", "--untracked-files=all");
            Assert.Null(await new GitWorkspaceService().ReadConfiguredPullRequestDraftInputsAsync(root, head, token));
            Assert.Equal(refs, await Git("show-ref"));
            Assert.Equal(head, await Git("rev-parse", "HEAD"));
            Assert.Equal(indexBytes, await File.ReadAllBytesAsync(index, token));
            Assert.Equal(status, await Git("status", "--porcelain=v1", "--untracked-files=all"));
            Assert.False(Directory.Exists(Path.Combine(root, "docs")));
            Assert.Equal("", await Git("remote"));
        }
        finally { fixture.Delete(recursive: true); }

        Task<string> Git(params string[] args) => ExecuteGit(args);
        async Task<string> ExecuteGit(string[] args, string? input = null)
        {
            var command = await ProjectMachine.Local.RunAsync(root, "git", args, token, input: input, environment: env);
            Assert.True(command.ExitCode == 0, command.StdErr);
            return command.StdOut.TrimEnd('\r', '\n');
        }
    }

    [Theory]
    [InlineData("trimmed-docs", "docs body")]
    [InlineData("direct-precedence", "fixed direct")]
    [InlineData("fixed-link-root-precedence", "safe root")]
    [InlineData("root-existing", "")]
    [InlineData("directory-precedence", "directory body")]
    [InlineData("directory-ambiguous", "")]
    [InlineData("directory-empty", "")]
    [InlineData("docs-missing", "")]
    [InlineData("docs-file", "")]
    [InlineData("docs-link", "")]
    [InlineData("template-link", "")]
    [InlineData("template-tree", "")]
    [InlineData("template-gitlink", "")]
    [InlineData("case-collision", "")]
    [InlineData("non-ascii-near-match", "")]
    [InlineData("oversized-listing", null)]
    [InlineData("oversized-blob", null)]
    [InlineData("nul-blob", null)]
    [InlineData("invalid-utf8", null)]
    public async Task MixedCaseDocsFallbackOnlyReadsBoundedUniqueOrdinaryCommittedBlob(string scenario, string? expected)
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-pr-mixed-docs-boundary-");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = budget.Token;
        var root = fixture.FullName;
        const string direct = ".github/pull_request_template.md";
        const string rootTemplate = "pull_request_template.md";
        const string docsTemplate = "docs/PuLl_ReQuEsT_TeMpLaTe.Md";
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
            await Git("config", "core.symlinks", "false");
            await Git("config", "core.ignorecase", "false");
            await FileAt("base.txt", "base\n");
            await Git("add", "--", "base.txt");
            await Commit("Initial commit");
            var initial = await Git("rev-parse", "HEAD");
            if (scenario is not ("docs-missing" or "docs-file" or "docs-link" or
                "template-link" or "template-tree" or "template-gitlink" or "case-collision" or
                "non-ascii-near-match" or "oversized-blob" or "nul-blob" or "invalid-utf8"))
                await FileAt(docsTemplate, "  docs body  \n");
            if (scenario == "direct-precedence") await FileAt(direct, "fixed direct");
            if (scenario is "fixed-link-root-precedence" or "root-existing") await FileAt(rootTemplate, "safe root");
            if (scenario == "directory-precedence") await FileAt(".github/PULL_REQUEST_TEMPLATE/one.md", "directory body");
            if (scenario == "directory-ambiguous")
            {
                await FileAt(".github/PULL_REQUEST_TEMPLATE/one.md", "one");
                await FileAt(".github/PULL_REQUEST_TEMPLATE/two.md", "two");
            }
            if (scenario == "directory-empty") await FileAt(".github/PULL_REQUEST_TEMPLATE/one.md", " \n");
            if (scenario == "docs-missing") await FileAt("base-note.txt", "unrelated root document");
            if (scenario == "docs-file") await FileAt("docs", "not a directory");
            if (scenario == "template-tree") await FileAt(docsTemplate + "/nested.md", "not direct");
            if (scenario == "non-ascii-near-match") await FileAt("docs/PuLl_ReQue\u017Ft_TeMpLaTe.Md", "not an ASCII match");
            if (scenario == "oversized-blob") await FileAt(docsTemplate, new string('x', 65_537));
            if (scenario == "nul-blob") await FileAt(docsTemplate, "a\0b");
            if (scenario == "invalid-utf8")
            {
                Directory.CreateDirectory(Path.Combine(root, "docs"));
                await File.WriteAllBytesAsync(Path.Combine(root, docsTemplate), [0xff, 0xfe, 0x80], token);
            }
            await Git("add", "--", ".");
            if (scenario == "fixed-link-root-precedence") await StageLink(direct);
            if (scenario == "docs-link") await StageLink("docs");
            if (scenario == "template-link") await StageLink(docsTemplate);
            if (scenario == "template-gitlink")
                await Git("update-index", "--add", "--cacheinfo", "160000," + initial + "," + docsTemplate);
            if (scenario == "case-collision")
            {
                var first = await ExecuteGit(["hash-object", "-w", "--stdin"], "first");
                var second = await ExecuteGit(["hash-object", "-w", "--stdin"], "second");
                await Git("update-index", "--add", "--cacheinfo", "100644," + first + "," + docsTemplate);
                await Git("update-index", "--add", "--cacheinfo", "100644," + second + ",docs/PULL_REQUEST_TEMPLATE.MD");
            }
            if (scenario == "oversized-listing")
            {
                // Large metadata, one inert shared guide blob; don't manufacture
                // thousands of large unrelated file bodies.
                var blob = await ExecuteGit(["hash-object", "-w", "--stdin"], "guide");
                var entries = new StringBuilder();
                var longName = new string('a', 180);
                for (int i = 0; i < 1200; i++)
                    entries.Append("100644 ").Append(blob).Append('\t').Append("docs/")
                        .Append(i).Append('-').Append(longName).Append(".md\n");
                await ExecuteGit(["update-index", "--index-info"], entries.ToString());
            }
            await Commit("Base templates");
            var basis = await Git("rev-parse", "HEAD");
            if (scenario == "oversized-listing")
                Assert.True(Encoding.UTF8.GetByteCount(await Git("ls-tree", "-z", basis + ":docs")) > 256 * 1024);
            if (scenario == "case-collision")
                Assert.Equal(2, (await Git("ls-tree", "-z", basis + ":docs")).Split('\0', StringSplitOptions.RemoveEmptyEntries).Length);
            await Git("update-ref", baseRef, basis);
            await Git("switch", "-qc", "feature");
            await Git("config", "branch.feature.t3-merge-base-ref", baseRef);
            await FileAt("feature.txt", "feature change\n");
            // Leave synthetic index records alone; stage only this feature.
            await Git("add", "--", "feature.txt");
            await Commit("Feature commit");
            var head = await Git("rev-parse", "HEAD");
            var refs = await Git("show-ref");
            var index = await Git("rev-parse", "--path-format=absolute", "--git-path", "index");
            var indexBytes = await File.ReadAllBytesAsync(index, token);
            var before = await Git("status", "--porcelain=v1", "--untracked-files=all");
            var preview = await new GitWorkspaceService().ReadConfiguredPullRequestDraftInputsAsync(root, head, token);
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
            Assert.Equal(before, await Git("status", "--porcelain=v1", "--untracked-files=all"));
            Assert.Equal("", await Git("remote"));
            Assert.False(File.Exists(Path.Combine(root, ".git", "FETCH_HEAD")));
        }
        finally { fixture.Delete(recursive: true); }

        async Task StageLink(string path)
        {
            var blob = await ExecuteGit(["hash-object", "-w", "--stdin"], "../INERT_LINK_TARGET");
            await Git("update-index", "--add", "--cacheinfo", "120000," + blob + "," + path);
            Assert.Contains("120000", await Git("ls-files", "--stage", "--", path));
        }
        async Task FileAt(string name, string body)
        {
            var file = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, body, token);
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
