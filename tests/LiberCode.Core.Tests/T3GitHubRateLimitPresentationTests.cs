using LiberCode.Core.Integrations;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3GitHubRateLimitPresentationTests
{
    [Theory]
    [InlineData("github requests are paused until the rate limit resets")]
    [InlineData("rate-limited")]
    [InlineData("rate_limited")]
    [InlineData("too many requests")]
    public void WrappedRateLimitTextMapsToAFixedMessageWithoutTheEndpoint(string reason)
    {
        var stderr = "Failed to fetch remote environment endpoint http://127.0.0.1:49477/api/pull-requests/diff " +
            "(PullRequestOperationError: Pull request operation diff failed: " + reason + ").";
        var status = GitHubSourceControlService.GitHubCliFailure(1, stderr);
        Assert.Equal("已达到 GitHub 请求上限。请在限额重置后重试。", status);
        Assert.DoesNotContain("127.0.0.1", status);
        Assert.DoesNotContain("PullRequestOperationError", status);
    }

    [Theory]
    [InlineData(1, "HTTP 403: Repository access forbidden (https://example.invalid/secret)",
        "无法读取 GitHub 仓库数据。请检查仓库访问权限和网络连接。")]
    [InlineData(4, "Ambiguous stderr: rate limit", "GitHub CLI 未登录，或当前凭据已失效。请在运行 gh 的设备检查登录状态。")]
    [InlineData(2, "Ambiguous stderr: rate limit", "GitHub CLI 请求已取消。")]
    public void OnlyAnExplicitRateLimitWithoutHigherPriorityStatusChangesTheMessage(int code, string error, string expected) =>
        Assert.Equal(expected, GitHubSourceControlService.GitHubCliFailure(code, error));
}
