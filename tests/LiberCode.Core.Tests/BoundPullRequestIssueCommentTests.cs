using System.Diagnostics;
using System.Text;
using LiberCode.Core.Integrations;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class BoundPullRequestIssueCommentTests
{
    private const string Repo = "acme/widgets";
    private const string Url = "https://github.com/acme/widgets/pull/42";
    private const string Anchor = Url + "#issuecomment-999";

    [Theory]
    [InlineData("exact", 1, true)]
    [InlineData("other-repo", 0, false)]
    [InlineData("route-change", 1, false)]
    [InlineData("wrong-number", 1, false)]
    [InlineData("wrong-url", 1, false)]
    [InlineData("duplicate", 1, false)]
    [InlineData("stdout-bytes", 1, false)]
    [InlineData("stderr-bytes", 1, false)]
    [InlineData("git-bytes", 0, false)]
    [InlineData("escaped-anchor", 0, false)]
    public async Task AssertExactIdentityAndLocalBudgets(string test, int expectedProviderReads, bool accepted)
    {
        // The offline gate does not carry gh override environment variables.
        Assert.True(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GH_REPO")));
        Assert.True(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GH_HOST")));
        var calls = new List<string>();
        int routeReads = 0;
        var service = new GitHubSourceControlService(new ProjectMachine(command: (cwd, exe, args, input, environment, _) =>
        {
            Assert.Equal("checkout", cwd);
            Assert.Null(input);
            if (exe == "git")
            {
                calls.Add(args[0]);
                if (args[0] == "config")
                {
                    Assert.Equal("--get-regexp", args[1]);
                    return Task.FromResult((1, "", ""));
                }
                Assert.Equal(new[] { "remote", "-v" }, args);
                var read = ++routeReads;
                var name = test == "other-repo" || test == "route-change" && read == 2 ? "acme/other" : Repo;
                return Task.FromResult((0,
                    test == "git-bytes" ? new string('é', 32_769) : $"origin\thttps://github.com/{name}.git (fetch)\n",
                    ""));
            }
            Assert.Equal("gh", exe);
            calls.Add(exe);
            Assert.Equal(new[] { "pr", "view", "42", "--repo", "github.com/" + Repo, "--json", "number,url,comments" }, args);
            Assert.Equal("1", environment!["GH_PROMPT_DISABLED"]);
            var number = test == "wrong-number" ? 43 : 42;
            var url = test == "wrong-url" ? Url + "/extra" : Url;
            var exactJson = $$"""{"url":"{{Anchor}}","author":{"login":"reviewer"},"body":"exact reply"}""";
            var extra = test == "duplicate" ? "," + exactJson : "";
            var json = $$"""{"number":{{number}},"url":"{{url}}","comments":[{"url":"{{Url}}#issuecomment-998","body":"decoy"},{{exactJson}}{{extra}}]}""";
            return Task.FromResult((0,
                test == "stdout-bytes" ? new string('é', 262_145) : json,
                test == "stderr-bytes" ? new string('é', 16_385) : ""));
        }));
        var result = await service.ReadBoundPullRequestIssueCommentAsync("checkout", "github.com/" + Repo, 42, Url,
            test == "escaped-anchor" ? Url + "#issuecomment-%3999" : Anchor, CancellationToken.None);
        Assert.Equal(expectedProviderReads, calls.Count(call => call == "gh"));
        if (accepted)
        {
            Assert.Equal(new[] { "remote", "config", "gh", "remote", "config" }, calls);
            Assert.Equal(Anchor, Assert.IsType<PullRequestCommentItem>(result).IssueCommentUrl);
            Assert.Equal("exact reply", result!.Body);
        }
        else Assert.Null(result);
        if (test == "escaped-anchor") Assert.Empty(calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealLinuxChildEitherPipeFailsAsAWhole(bool stderr)
    {
        if (!OperatingSystem.IsLinux()) return;
        // Real local process with known multibyte output. No shell inputs or external endpoint.
        var info = new ProcessStartInfo("/usr/bin/printf");
        if (stderr)
        {
            info.FileName = "/bin/sh";
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add(@"printf '\303\251\303\251' >&2");
        }
        else info.ArgumentList.Add("éé");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAsync<InvalidDataException>(() => ProjectMachine.RunProcessAsync(info, null,
            timeout.Token, new UTF8Encoding(false, true), maximumOutputBytes: 3, boundedUtf8ErrorBytes: 3));
    }
}
