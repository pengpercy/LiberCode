using System.Diagnostics;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeStartupProbeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LocalProbeUsesTheManagedMcpPolicyWithoutChangingTurnLaunch(bool managed)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) return;
        var launch = new ProviderLaunch("claude", [], new Dictionary<string, string>
        {
            ["HTTPS_PROXY"] = "http://proxy.example.invalid:8080",
            ["FORCE_CODE_TERMINAL"] = "1"
        }) { RemovedEnvironment = ["CLAUDECODE"] };
        string? checkedPath = null;
        var probe = ProviderSetup.PrepareClaudeModelProbe(launch, path =>
        {
            checkedPath = path;
            return managed;
        });

        Assert.NotNull(checkedPath);
        Assert.Equal("managed-mcp.json", Path.GetFileName(checkedPath));
        Assert.Equal(!managed, probe.Arguments.Contains("--strict-mcp-config"));
        Assert.Contains("""{"mcpServers":{}}""", probe.Arguments);
        Assert.Contains("--no-session-persistence", probe.Arguments);
        Assert.Contains("""{"disableAllHooks":true}""", probe.Arguments);
        Assert.Equal("1", launch.Environment["FORCE_CODE_TERMINAL"]);
        Assert.DoesNotContain("CLAUDE_CODE_AUTO_CONNECT_IDE", launch.Environment.Keys);

        var start = new ProcessStartInfo("claude");
        start.Environment["CLAUDECODE"] = "outer";
        start.Environment["FORCE_CODE_TERMINAL"] = "outer";
        probe.Launch.Apply(start);
        Assert.DoesNotContain("CLAUDECODE", start.Environment.Keys);
        Assert.DoesNotContain("FORCE_CODE_TERMINAL", start.Environment.Keys);
        Assert.Equal("http://proxy.example.invalid:8080", start.Environment["HTTPS_PROXY"]);
        Assert.Equal("false", start.Environment["ENABLE_CLAUDEAI_MCP_SERVERS"]);
        Assert.Equal("0", start.Environment["CLAUDE_CODE_AUTO_CONNECT_IDE"]);
        Assert.Equal("1", start.Environment["CLAUDE_CODE_IDE_SKIP_AUTO_INSTALL"]);
    }

    [Fact]
    public void RemoteProbeNeverChecksTheLocalsManagedMcpFiles()
    {
        var launch = new ProviderLaunch("claude", [], new Dictionary<string, string>(),
            new RemoteProviderExecution("fixture.example.invalid", "/tmp"));
        var probe = ProviderSetup.PrepareClaudeModelProbe(launch,
            _ => throw new InvalidOperationException("Cannot inspect a local marker for SSH"));
        Assert.Same(launch, probe.Launch);
        Assert.Contains("--strict-mcp-config", probe.Arguments);
        Assert.DoesNotContain("--no-session-persistence", probe.Arguments);
    }

    [Fact]
    public async Task LocalModelDetectionSendsInitializeWithProbeOnlySettings()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-claude-startup-");
        try
        {
            var binary = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "claude-fixture"), """
                #!/bin/sh
                if [ "$1" = '--version' ]; then
                    printf '%s\n' '2.1.200 (Claude Code)'
                    exit 0
                fi
                if [ "$1 $2" = 'auth status' ]; then
                    printf '%s\n' '{"loggedIn":true}'
                    exit 0
                fi
                [ "$ENABLE_CLAUDEAI_MCP_SERVERS" = 'false' ] || exit 2
                [ "$CLAUDE_CODE_AUTO_CONNECT_IDE" = '0' ] || exit 3
                [ "$CLAUDE_CODE_IDE_SKIP_AUTO_INSTALL" = '1' ] || exit 4
                [ -z "$FORCE_CODE_TERMINAL" ] || exit 5
                [ "$HTTPS_PROXY" = 'http://proxy.example.invalid:8080' ] || exit 6
                no_history=no
                no_hooks=no
                for arg in "$@"; do
                    case "$arg" in
                        --no-session-persistence) no_history=yes ;;
                        '{"disableAllHooks":true}') no_hooks=yes ;;
                    esac
                done
                [ "$no_history $no_hooks" = 'yes yes' ] || exit 7
                IFS= read -r input || exit 8
                case "$input" in
                    *'"request_id":"models"'*'"subtype":"initialize"'*) ;;
                    *) exit 9 ;;
                esac
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"models","response":{"models":[{"value":"private-fixture-model"}]}}}'
                """);
            var instance = new ProviderInstanceInfo("fixture-claude", ProviderDriverKind.Claude, "Claude", "",
                false, false, [], new(BinaryPath: binary, ServerUrl: "https://gateway.example.invalid",
                    Proxy: new ProviderProxySettings("", "http://proxy.example.invalid:8080", "", "")));
            var setup = new ProviderSetup(root.FullName);
            var result = await ExecutableFixture.RunAsync(() => setup.DetectAsync(instance, ""));
            Assert.Equal(ProviderHealth.ReadyWithUnknownLogin, result.Health);
            Assert.False(result.Instance.IsAuthenticated);
            Assert.Equal("private-fixture-model", Assert.Single(result.Instance.Models).Id);
        }
        finally { root.Delete(recursive: true); }
    }
}
