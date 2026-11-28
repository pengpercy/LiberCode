using System.Security.Cryptography;
using System.Text;
using LiberCode.Contracts;
using LiberCode.Core.Automation;
using LiberCode.Core.Integrations;
using LiberCode.Core.Secrets;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class M6EcosystemTests
{
    [Fact]
    public void ProviderRouter_RegistersAllElevenBuiltInDrivers()
    {
        var router = new ProviderRouter();
        foreach (var kind in Enum.GetValues<ProviderDriverKind>())
        {
            var driver = router.Resolve(kind);
            Assert.NotNull(driver);
            Assert.Equal(kind, driver!.Kind);
        }
        Assert.Equal(11, router.RegisteredDrivers.Count);
    }

    [Fact]
    public void ScheduledTaskService_VerifiesHmacSha256WebhookSignatures()
    {
        var svc = new ScheduledTaskService();
        var task = svc.Upsert(new ScheduledTaskRecord("", "Nightly Audit", "Run tests", ScheduleTriggerKind.Webhook, true, WebhookSecret: "top-secret"));
        Assert.Single(svc.List());

        var payload = Encoding.UTF8.GetBytes("""{"event":"push","branch":"main"}""");
        var sig = "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes("top-secret"), payload)).ToLowerInvariant();

        Assert.True(ScheduledTaskService.VerifyWebhookHmacSha256("top-secret", payload, sig));
        Assert.False(ScheduledTaskService.VerifyWebhookHmacSha256("top-secret", payload, "sha256=deadbeef"));
        Assert.True(svc.Delete(task.TaskId));
    }

    [Fact]
    public void GitHubSourceControlService_ParsesPrAndIssueJsonZeroReflection()
    {
        const string prJson = """[{"number":42,"title":"Add NativeAOT CI","state":"OPEN","url":"https://github.com/org/repo/pull/42","headRefName":"feat/aot"}]""";
        var prs = GitHubSourceControlService.ParsePullRequestsJson(prJson);
        Assert.Single(prs);
        Assert.Equal(42, prs[0].Number);
        Assert.Equal("feat/aot", prs[0].HeadRefName);

        const string issueJson = """[{"number":7,"title":"Support Linux Wayland","state":"OPEN","url":"https://github.com/org/repo/issues/7"}]""";
        var issues = GitHubSourceControlService.ParseIssuesJson(issueJson);
        Assert.Single(issues);
        Assert.Equal(7, issues[0].Number);
    }

    [Fact]
    public void EphemeralSecretDelivery_WritesAndWipesSecretFile()
    {
        string path;
        using (var secret = EphemeralSecretDelivery.Create("super-secret-token"))
        {
            path = secret.FilePath;
            Assert.True(File.Exists(path));
            Assert.Equal("super-secret-token", File.ReadAllText(path));
        }
        Assert.False(File.Exists(path));
    }
}
