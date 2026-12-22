using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class GitPullRequestDirectoryTemplateTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ReadsSingleCommittedTemplateFromConventionalDirectoryOnConfiguredBase()
    {
        // Frozen gitHubChangeRequestTemplate.test.ts:87. Real local Git fixture,
        // no remotes contacted, no publication, no provider invocation.
        var fixture = Directory.CreateTempSubdirectory("libercode-pr-directory-template-");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = budget.Token;
        var root = fixture.FullName;
        const string template = ".github/PULL_REQUEST_TEMPLATE/template.MD";
        const string baseRef = "refs/remotes/upstream/release";
        var env = new Dictionary<string, string>
        {
            ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
            ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_TERMINAL_PROMPT"] = "0"
        };
        try
        {
            await Git("init", "-qb", "main", "--template=");
            await FileAt("base.txt", "base\n");
            await FileAt(template, "directory template");
            await Commit("Base committed directory template");
            var basis = await Git("rev-parse", "HEAD");
            await Git("update-ref", baseRef, basis);
            await Git("switch", "-qc", "feature");
            await Git("config", "branch.feature.t3-merge-base-ref", baseRef);
            await FileAt(template, "FEATURE TEMPLATE DECOY");
            await FileAt("feature.txt", "feature work\n");
            await Commit("Feature change");
            var head = await Git("rev-parse", "HEAD");
            await FileAt(template, "DIRTY TEMPLATE DECOY");
            var refs = await Git("show-ref");
            var index = await Git("rev-parse", "--path-format=absolute", "--git-path", "index");
            var indexBytes = await File.ReadAllBytesAsync(index, token);
            var templateBytes = await File.ReadAllBytesAsync(Path.Combine(root, template), token);
            var sourceState = await Git("status", "--porcelain=v1", "--untracked-files=all");

            var service = new GitWorkspaceService();
            var preview = await service.ReadConfiguredPullRequestDraftInputsAsync(root, head, token);
            Assert.NotNull(preview);
            Assert.Equal(baseRef, preview.BaseReference);
            Assert.Equal(basis, preview.BaseCommit);
            Assert.Equal(head, preview.HeadCommit);
            Assert.Equal("Feature change", preview.CommitSummary);
            Assert.Contains("feature.txt", preview.DiffSummary);
            Assert.Contains("+feature work", preview.DiffPatch);
            Assert.Equal("directory template", await Git("show", basis + ":" + template));
            Assert.Equal("FEATURE TEMPLATE DECOY", await Git("show", head + ":" + template));
            await AssertUnchanged(refs, head, index, indexBytes, templateBytes, sourceState);
            output.WriteLine("native PR directory template preflight: exact local configured base/head and committed directory template, feature and dirty decoys, read-only preview leaves refs/index/files unchanged");

            if (preview.ChangeRequestTemplate == "")
                output.WriteLine("native PR directory template old outcome: valid local draft preview has no directory template body");
            Assert.True(preview.ChangeRequestTemplate == "directory template",
                "native PR directory template red: local draft must select the single committed template.MD from the conventional base-tree directory");
            await AssertUnchanged(refs, head, index, indexBytes, templateBytes, sourceState);
            output.WriteLine("native PR directory template accepted: exact committed base template, feature and dirty decoys ignored, refs/index/files unchanged");
        }
        finally { fixture.Delete(recursive: true); }

        async Task AssertUnchanged(string refs, string head, string index, byte[] indexBytes, byte[] templateBytes,
            string sourceState)
        {
            Assert.Equal(refs, await Git("show-ref"));
            Assert.Equal(head, await Git("rev-parse", "HEAD"));
            Assert.Equal(indexBytes, await File.ReadAllBytesAsync(index, token));
            Assert.Equal(templateBytes, await File.ReadAllBytesAsync(Path.Combine(root, template), token));
            Assert.Equal(sourceState, await Git("status", "--porcelain=v1", "--untracked-files=all"));
        }
        async Task FileAt(string name, string body)
        {
            var path = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, body, token);
        }
        async Task Commit(string message)
        {
            await Git("add", "--", ".");
            await Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "-qm", message);
        }
        async Task<string> Git(params string[] args)
        {
            var command = await ProjectMachine.Local.RunAsync(root, "git", args, token, environment: env);
            Assert.True(command.ExitCode == 0, command.StdErr);
            return command.StdOut.TrimEnd('\r', '\n');
        }
    }
}
