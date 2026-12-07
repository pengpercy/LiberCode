using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpRegistryStatusDetectionTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-acp-registry-probe-");

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task UsesSameSessionConfigNotificationsAndDeletesOnlyWhenAdvertised(bool updateBeforeReply, bool canDelete)
    {
        if (OperatingSystem.IsWindows()) return;
        var binary = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "agent"), $$$$"""
            #!/bin/sh
            IFS= read -r request || exit 2
            case "$request" in *'"method":"initialize"'*) ;; *) exit 3;; esac
            printf '%s\n' '{"id":1,"result":{"protocolVersion":1,"agentInfo":{"version":"2.1.0"},"agentCapabilities":{"sessionCapabilities":{{{{(canDelete ? "{\"delete\":{}}" : "{}")}}}}}}}'
            IFS= read -r request || exit 4
            case "$request" in *'"method":"session/new"'*'"mcpServers":[]'*) ;; *) exit 5;; esac
            printf '%s\n' '{"method":"session/update","params":{"sessionId":"unrelated","update":{"sessionUpdate":"config_option_update","configOptions":[{"category":"model","type":"select","options":[{"value":"foreign-a"},{"value":"foreign-b"}]}]}}}'
            live() {
              printf '%s\n' '{"method":"session/update","params":{"sessionId":"probe:session.01","update":{"sessionUpdate":"config_option_update","configOptions":[{"category":"model","type":"select","currentValue":"later","options":[{"value":"later","name":"Later"},{"value":"extra","name":"Extra"}]}]}}}'
            }
            if [ '{{{{(updateBeforeReply ? "before" : "after")}}}}' = 'before' ]; then live; fi
            printf '%s\n' '{"id":2,"result":{"sessionId":"probe:session.01","models":{"currentModelId":"single","availableModels":[{"modelId":"single","name":"Single"}]}}}'
            if [ '{{{{(updateBeforeReply ? "before" : "after")}}}}' = 'after' ]; then live; fi
            if IFS= read -r request; then
                printf '%s\n' "$request" > "$0.cleanup"
                printf '%s\n' '{"id":3,"result":{}}'
            fi
            """ + "\n");
        var result = await Detect(binary);
        Assert.Equal(ProviderHealth.ReadyWithUnknownLogin, result.Health);
        Assert.False(result.Instance.IsAuthenticated);
        Assert.Equal("2.1.0", result.Version);
        Assert.Equal(["later", "extra"], result.Instance.Models.Select(model => model.Id));
        if (canDelete)
        {
            var cleanup = await File.ReadAllTextAsync(binary + ".cleanup");
            Assert.Contains("\"method\":\"session/delete\"", cleanup);
            Assert.Contains("\"sessionId\":\"probe:session.01\"", cleanup);
            Assert.DoesNotContain("unrelated", cleanup);
        }
        else Assert.False(File.Exists(binary + ".cleanup"));
    }

    [Theory]
    [InlineData("-32000", "provider error", ProviderHealth.SignedOut)]
    [InlineData("-32603", "No credentials were provided", ProviderHealth.SignedOut)]
    [InlineData("-32603", "Agent failed while loading", ProviderHealth.Unverified)]
    public async Task AuthClassificationOnlyLooksAtFailedSessionAndPresentsT3Hint(string code, string error, ProviderHealth expected)
    {
        if (OperatingSystem.IsWindows()) return;
        var binary = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "agent"), $$$$"""
            #!/bin/sh
            IFS= read -r request || exit 2
            printf '%s\n' '{"id":1,"result":{"protocolVersion":1,"authMethods":[{"id":"browser","name":"Browser"},{"id":"terminal","name":"Terminal","type":"terminal"}]}}'
            IFS= read -r request || exit 3
            printf '%s\n' '{"id":2,"error":{"code":{{{{code}}}},"message":"{{{{error}}}}"}}'
            if IFS= read -r request; then printf '%s\n' "$request" > "$0.unexpected"; fi
            """ + "\n");
        var result = await Detect(binary);
        Assert.Equal(expected, result.Health);
        Assert.Empty(result.Instance.Models);
        Assert.False(result.Instance.IsAuthenticated);
        if (expected == ProviderHealth.SignedOut)
        {
            Assert.Contains("登录终端将在此环境运行", result.Detail);
            Assert.Equal("Terminal", Assert.Single(result.DetailValues!));
        }
        else Assert.Equal("ACP 智能体无法创建测试会话。", result.Detail);
        Assert.False(File.Exists(binary + ".unexpected"));
    }

    [Fact]
    public async Task SuccessfulAgentWithoutModelInventoryGetsItsNativeDefault()
    {
        if (OperatingSystem.IsWindows()) return;
        var binary = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "agent"), """
            #!/bin/sh
            IFS= read -r request || exit 2
            printf '%s\n' '{"id":1,"result":{"protocolVersion":1}}'
            IFS= read -r request || exit 3
            printf '%s\n' '{"id":2,"result":{"sessionId":"empty-probe"}}'
            """ + "\n");
        var result = await Detect(binary);
        Assert.Equal(ProviderHealth.ReadyWithUnknownLogin, result.Health);
        Assert.False(result.Instance.IsAuthenticated);
        Assert.Equal("default", Assert.Single(result.Instance.Models).Id);
    }

    private Task<ProviderDetection> Detect(string binary) =>
        ExecutableFixture.RunAsync(() => new ProviderSetup(_root.FullName).DetectAsync(
            new("acp", ProviderDriverKind.AcpRegistry, "ACP fixture", "", false, false, [],
                new(BinaryPath: binary, LoginMethod: "terminal")), ""));

    public void Dispose() => _root.Delete(recursive: true);
}
