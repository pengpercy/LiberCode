using LiberCode.Core.Integrations;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3SourceControlMetadataTests
{
    [Theory]
    [InlineData("git@github.com:owner/repo.git", "ssh", false)]
    [InlineData("ssh://git@github.com/owner/repo.git", "ssh", false)]
    [InlineData("github.com:owner/repo.git", "ssh", true)]
    [InlineData("https://github.com/owner/repo.git", "https", false)]
    [InlineData("C:/repos/repo", null, false)]
    [InlineData("-fixture-option=value@github.com:owner/repo.git", null, false)]
    public async Task OnlyParsedHostedMetadataReachesReadOnlyRepositoryTarget(string text, string? scheme, bool userlessSsh)
    {
        var metadata = GitHubSourceControlService.ParseRemoteMetadata(text);
        Assert.Equal(scheme, metadata?.Scheme);
        Assert.Equal(userlessSsh, metadata is { Scheme: "ssh", UserInfo.Length: 0 });
        if (metadata is not null)
        {
            Assert.Equal("github.com", metadata.Host);
            Assert.Equal("/owner/repo.git", metadata.AbsolutePath);
        }

        var calls = new List<string>();
        var machine = new ProjectMachine("fixture", (_, executable, args, _, _, _) =>
        {
            calls.Add(executable + ":" + args[0]);
            if (executable == "git" && args.SequenceEqual(["remote", "-v"]))
                return Task.FromResult((0, $"origin {text} (fetch)\n", ""));
            if (executable == "git" && args[0] == "config")
                return Task.FromResult((1, "", ""));
            Assert.Equal("gh", executable);
            Assert.Equal(new[] { "pr", "list" }, args.Take(2));
            Assert.Equal(new[] { "--repo", "github.com/owner/repo" }, args.TakeLast(2));
            Assert.DoesNotContain(text, args);
            return Task.FromResult((0, "[]", ""));
        });
        var result = await new GitHubSourceControlService(machine).GetOpenPullRequestsAsync("/fixture");
        Assert.Empty(result.Items);
        if (scheme is null)
        {
            Assert.NotNull(result.Error);
            Assert.Equal(["git:remote"], calls);
        }
        else
        {
            Assert.Null(result.Error);
            Assert.Equal(["git:remote", "git:config", "gh:pr"], calls);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MergedPullRequestLookupRejectsInvalidFetchOrPushMetadataBeforeHostingLookup(bool invalidPush)
    {
        const string invalid = "-fixture-option=value@github.com:owner/repo.git";
        var calls = new List<string>();
        var machine = new ProjectMachine("fixture", (_, executable, args, _, _, _) =>
        {
            Assert.Equal("git", executable);
            calls.Add(string.Join(' ', args.Take(3)));
            if (args.SequenceEqual(["remote"])) return Task.FromResult((0, "origin\n", ""));
            if (args[0] == "config") return Task.FromResult((1, "", ""));
            Assert.Equal("get-url", args[1]);
            return Task.FromResult((0, (!invalidPush || args.Contains("--push") ?
                invalid : "github.com:owner/repo.git") + "\n", ""));
        });
        var service = new GitHubSourceControlService(machine);
        Assert.False(await service.HasMergedHeadAsync("/fixture", "feature", new string('a', 40), CancellationToken.None));
        Assert.Equal(invalidPush
            ? new[] { "remote", "remote get-url --", @"config --get-regexp ^(branch\..*\.(remote|pushremote)|remote\.pushdefault)$", "remote get-url --push" }
            : ["remote", "remote get-url --"], calls);
    }
}
