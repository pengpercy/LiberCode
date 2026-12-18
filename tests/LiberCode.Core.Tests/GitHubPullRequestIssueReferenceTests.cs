using System.Text;
using System.Text.Json;
using LiberCode.Core.Integrations;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitHubPullRequestIssueReferenceTests
{
    private const string Host = "ghe.example.com";
    private const string Repository = "acme/web";

    [Fact]
    public async Task AdmitsTheExactObservedHttpsRepositoryWithoutRewritingTheBody()
    {
        var row = await Observe("https://ghe.example.com/acme/web/pull/7", verified: true);
        Assert.Equal("Fixes #5", row.Body);
        var repository = Assert.IsType<Uri>(row.IssueReferenceRepository);
        Assert.Equal("https://ghe.example.com/acme/web/", repository.AbsoluteUri);
        Assert.Equal("https://ghe.example.com/acme/web/issues/5", new Uri(repository, "issues/5").AbsoluteUri);
    }

    [Fact]
    public async Task RefusesUnboundOrDifferentAdvertisedRepositoryIdentity()
    {
        foreach (var address in new[]
        {
            "https://ghe.example.com/wrong/web/pull/7",
            "https://elsewhere.example.com/acme/web/pull/7",
            "https://ghe.example.com/acme/web/pull/8",
            "http://ghe.example.com/acme/web/pull/7",
            "https://someone@ghe.example.com/acme/web/pull/7",
            "https://ghe.example.com:443/acme/web/pull/7",
            "https://ghe.example.com/acme/./web/pull/7",
            "https://ghe.example.com/acme/web/pull/%37",
            "https://ghe.example.com/acme/web/pull/7?from=preview",
        })
        {
            var row = await Observe(address, verified: true);
            Assert.Equal(address, row.Url);
            Assert.Equal("Fixes #5", row.Body);
            Assert.Null(row.IssueReferenceRepository);
        }

        var unbound = await Observe("https://ghe.example.com/acme/web/pull/7", verified: false);
        Assert.Null(unbound.IssueReferenceRepository);
    }

    private static async Task<PullRequestDetail> Observe(string url, bool verified)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            writer.WriteStartObject();
            writer.WriteNumber("number", 7);
            writer.WriteString("url", url);
            writer.WriteString("body", "Fixes #5");
            writer.WriteEndObject();
            writer.WriteEndArray();
        }
        var payload = Encoding.UTF8.GetString(buffer.ToArray());
        var listed = false;
        var service = new GitHubSourceControlService(new ProjectMachine("fixture", (_, command, args, _, _, _) =>
        {
            if (command == "git" && args.SequenceEqual(["remote", "-v"]))
                return Task.FromResult((0, $"origin https://{Host}/{Repository}.git (fetch)\n", ""));
            if (command == "git" && args.SequenceEqual(["config", "--get-regexp", @"^remote\..*\.gh-resolved$"]))
                return Task.FromResult((0, verified ? "remote.origin.gh-resolved base\n" : "", ""));
            Assert.False(listed);
            Assert.Equal("gh", command);
            Assert.Equal(["pr", "list"], args.Take(2));
            if (verified) Assert.Equal(["--repo", $"{Host}/{Repository}"], args.TakeLast(2));
            else Assert.DoesNotContain("--repo", args);
            listed = true;
            return Task.FromResult((0, payload, ""));
        }));
        var (items, error, route) = await service.GetRecentPullRequestSnapshotAsync("/fixture");
        Assert.True(listed);
        Assert.Null(error);
        Assert.Equal(verified ? $"{Host}/{Repository}" : null, route);
        return Assert.Single(items);
    }
}
