using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeDetectionTests
{
    [Theory]
    [InlineData("""{"account":{"apiProvider":"firstParty","tokenSource":"none","apiKeySource":"none"}}""", ProviderHealth.SignedOut)]
    [InlineData("""{"account":{"tokenSource":"none","apiKeySource":"env"}}""", ProviderHealth.Ready)]
    [InlineData("""{"account":{"tokenSource":"none","email":"fixture@example.invalid"}}""", ProviderHealth.Ready)]
    [InlineData("""{"account":{"tokenSource":"none","subscriptionType":"pro"}}""", ProviderHealth.Ready)]
    [InlineData("""{"account":{"tokenSource":"none","apiProvider":"bedrock"}}""", ProviderHealth.Ready)]
    [InlineData("""{"account":{"tokenSource":"oauth"}}""", ProviderHealth.Ready)]
    [InlineData("""{}""", ProviderHealth.Ready)]
    public async Task MatchedInitializationSuppliesClaudeAccountEvidence(string initialization, ProviderHealth health)
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-claude-detection-");
        try
        {
            var binary = await ExecutableFixture.WriteAsync(Path.Combine(directory.FullName, "claude"), """
                #!/bin/sh
                if [ "$#" -eq 1 ] && [ "$1" = '--version' ]; then
                    printf '%s\n' 'v2.1.200 (Claude Code)' >&2
                    exit 0
                fi
                if [ "$*" = 'auth status' ]; then
                    : > "$0.used-auth-status"
                    exit 3
                fi
                [ "$MISE_OFFLINE" = 1 ] || exit 4
                IFS= read -r message || exit 5
                case "$message" in *'"request_id":"models"'*) ;; *) exit 6 ;; esac
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"models","response":__INITIALIZATION__}}'
                """.Replace("__INITIALIZATION__", initialization, StringComparison.Ordinal) + "\n");
            var instance = new ProviderInstanceInfo("claude-fixture", ProviderDriverKind.Claude, "Claude", "", false,
                false, [], new(BinaryPath: binary, ServerUrl: "https://api.anthropic.com"));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var result = await ExecutableFixture.RunAsync(() => new ProviderSetup(directory.FullName).DetectAsync(instance, "", deadline.Token));
            Assert.Equal(health, result.Health);
            Assert.Equal(health == ProviderHealth.Ready, result.Instance.IsAuthenticated);
            Assert.Equal("2.1.200", result.Version);
            Assert.False(File.Exists(binary + ".used-auth-status"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(1, "未匹配", "已安装，但运行失败")]
    [InlineData(0, "error", "在检查账号状态时失败")]
    [InlineData(0, "ignored", "无法从初始化结果确认")]
    public async Task VersionOrInitializationFailureNeverClaimsAuthenticated(int versionExit, string response, string expectedDetail)
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-claude-detection-");
        try
        {
            var binary = await ExecutableFixture.WriteAsync(Path.Combine(directory.FullName, "claude"), $$$"""
                #!/bin/sh
                if [ "$#" -eq 1 ] && [ "$1" = '--version' ]; then
                    printf '%s\n' '2.1.200 (Claude Code)'
                    exit {{{versionExit}}}
                fi
                : > "$0.ran-followup"
                IFS= read -r message || exit 5
                printf '%s\n' '{"type":"control_response","response":{"subtype":"{{{response}}}","request_id":"models"}}'
                """ + "\n");
            var instance = new ProviderInstanceInfo("claude-fixture", ProviderDriverKind.Claude, "Claude", "", false,
                false, [], new(BinaryPath: binary, ServerUrl: "https://api.anthropic.com"));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var result = await ExecutableFixture.RunAsync(() => new ProviderSetup(directory.FullName).DetectAsync(instance, "", deadline.Token));
            Assert.Equal(ProviderHealth.Unverified, result.Health);
            Assert.False(result.Instance.IsAuthenticated);
            if (versionExit != 0) Assert.Empty(result.Instance.Models);
            else Assert.NotEmpty(result.Instance.Models); // Informational bundled model metadata is not auth.
            Assert.Contains(expectedDetail, result.Detail);
            Assert.Equal(versionExit == 0, File.Exists(binary + ".ran-followup"));
        }
        finally { directory.Delete(recursive: true); }
    }
}
