using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class GitPullRequestEscapingTemplateTests(ITestOutputHelper output)
{
    [Fact]
    public async Task IgnoresCommittedEscapingTemplateAndReadsSafeRootTemplate()
    {
        // Frozen gitHubChangeRequestTemplate.test.ts:99. A real Git mode-120000
        // entry is sufficient; core.symlinks=false means no filesystem link is
        // created, and the inert outside file is never read by this fixture.
        var fixture = Directory.CreateTempSubdirectory("libercode-pr-escaping-template-");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = budget.Token;
        var root = Directory.CreateDirectory(Path.Combine(fixture.FullName, "repository")).FullName;
        var outside = Path.Combine(fixture.FullName, "outside.md");
        const string fixedTemplate = ".github/pull_request_template.md";
        const string safeTemplate = "pull_request_template.md";
        const string baseRef = "refs/remotes/upstream/release";
        const string sentinel = "LOCAL_SECRET_SENTINEL";
        var env = new Dictionary<string, string>
        {
            ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
            ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_NO_LAZY_FETCH"] = "1", ["GIT_NO_REPLACE_OBJECTS"] = "1"
        };
        try
        {
            await File.WriteAllTextAsync(outside, sentinel, token);
            await Git("init", "-qb", "main", "--template=");
            await Git("config", "core.symlinks", "false");
            await FileAt("base.txt", "base\n");
            await FileAt(safeTemplate, "safe template");
            await Git("add", "--", ".");
            var linkBlob = await ExecuteGit(["hash-object", "-w", "--stdin"], outside);
            await Git("update-index", "--add", "--cacheinfo", "120000," + linkBlob + "," + fixedTemplate);
            Assert.Contains("120000", await Git("ls-files", "--stage", "--", fixedTemplate));
            await Commit("Base escaping and safe root templates");
            var basis = await Git("rev-parse", "HEAD");
            Assert.Equal("120000 blob " + linkBlob + "\t" + fixedTemplate,
                await Git("ls-tree", basis, "--", fixedTemplate));
            Assert.Equal("safe template", await Git("show", basis + ":" + safeTemplate));
            await Git("update-ref", baseRef, basis);
            await Git("switch", "-qc", "feature");
            await Git("config", "branch.feature.t3-merge-base-ref", baseRef);
            await FileAt("feature.txt", "feature work\n");
            await Git("add", "--", "feature.txt");
            await Commit("Feature change");
            var head = await Git("rev-parse", "HEAD");
            await FileAt(safeTemplate, "DIRTY ROOT TEMPLATE DECOY");
            var rootBytes = await File.ReadAllBytesAsync(Path.Combine(root, safeTemplate), token);
            var refs = await Git("show-ref");
            var index = await Git("rev-parse", "--path-format=absolute", "--git-path", "index");
            var indexBytes = await File.ReadAllBytesAsync(index, token);
            var sourceState = await Git("status", "--porcelain=v1", "--untracked-files=all");
            Assert.Equal(basis, await Git("rev-parse", baseRef));
            Assert.Equal("Feature change", await Git("log", "-1", "--format=%s"));
            Assert.Contains("feature.txt", await Git("diff", "--name-only", basis, head, "--"));
            Assert.Equal("false", await Git("config", "--get", "core.symlinks"));

            var service = new GitWorkspaceService();
            var preview = await service.ReadConfiguredPullRequestDraftInputsAsync(root, head, token);
            await AssertUnchanged();
            output.WriteLine("native PR escaping template preflight: exact committed mode-120000 outside target and safe root blob on local configured base, dirty decoy and unchanged refs/index/files");
            if (preview is null)
                output.WriteLine("native PR escaping template old outcome: the committed escaping template rejects the entire valid base draft");
            Assert.True(preview is { ChangeRequestTemplate: "safe template" },
                "native PR escaping template red: local draft must skip the committed escaping link and read the safe root template without reading its target");
            Assert.Equal(baseRef, preview!.BaseReference);
            Assert.Equal(basis, preview.BaseCommit);
            Assert.Equal(head, preview.HeadCommit);
            Assert.Equal("Feature change", preview.CommitSummary);
            Assert.Contains("feature.txt", preview.DiffSummary);
            Assert.Contains("+feature work", preview.DiffPatch);
            Assert.DoesNotContain(sentinel, preview.ChangeRequestTemplate);
            Assert.DoesNotContain(outside, preview.ChangeRequestTemplate);
            await AssertUnchanged();
            output.WriteLine("native PR escaping template accepted: safe committed root body, inert escaping target excluded, refs/index/files unchanged");

            async Task AssertUnchanged()
            {
                Assert.Equal(refs, await Git("show-ref"));
                Assert.Equal(head, await Git("rev-parse", "HEAD"));
                Assert.Equal(indexBytes, await File.ReadAllBytesAsync(index, token));
                Assert.Equal(rootBytes, await File.ReadAllBytesAsync(Path.Combine(root, safeTemplate), token));
                Assert.Equal(sourceState, await Git("status", "--porcelain=v1", "--untracked-files=all"));
            }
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
