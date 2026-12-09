using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeGatewayStartupTests
{
    [Theory]
    [InlineData("https://gateway.example.invalid", true)]
    [InlineData("http://localhost:8080/api", true)]
    [InlineData("https://api.anthropic.com/v1", false)]
    [InlineData("https://API.ANTHROPIC.COM./v1", false)]
    [InlineData("file:///tmp/config", false)]
    [InlineData("not a URL", false)]
    public void LocalGatewayUsesUsableInheritedEndpointButHonorsExplicitReplacement(string inherited, bool gateway)
    {
        var launch = new ProviderLaunch("claude", [], new Dictionary<string, string>());
        Assert.Equal(gateway, ProviderSetup.IsLocalClaudeGateway(launch, inherited));
        Assert.False(ProviderSetup.IsLocalClaudeGateway(launch with
        {
            Environment = new Dictionary<string, string> { ["ANTHROPIC_BASE_URL"] = "https://api.anthropic.com" }
        }, inherited));
        Assert.False(ProviderSetup.IsLocalClaudeGateway(launch with
        {
            Remote = new("fixture.example.invalid", "/tmp")
        }, inherited));
    }

    [Theory]
    [InlineData("""{"type":"control_response","response":{"subtype":"success","request_id":"models","response":{"models":[{"value":"startup-fixture"}]}}}""", ProviderHealth.ReadyWithUnknownLogin, 1)]
    [InlineData("""{"type":"control_response","response":{"subtype":"success","request_id":"models","response":{"models":[]}}}""", ProviderHealth.ReadyWithUnknownLogin, 0)]
    [InlineData("""{"type":"control_response","response":{"subtype":"error","request_id":"models"}}""", ProviderHealth.Unverified, 0)]
    [InlineData("""{"type":"control_response","response":{"subtype":"success","request_id":"stale","response":{"models":[{"value":"wrong"}]}}}""", ProviderHealth.Unverified, 0)]
    public async Task GatewayRequiresItsOwnInitializationAndDoesNotClaimLogin(string frame, ProviderHealth expected, int models)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-claude-gateway-");
        try
        {
            var authStatusMarker = Path.Combine(root.FullName, "auth-status-ran");
            var binary = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "claude-fixture"), """
                #!/bin/sh
                if [ "$1" = '--version' ]; then
                    printf '%s\n' '2.1.200 (Claude Code)'
                    exit 0
                fi
                if [ "$1 $2" = 'auth status' ]; then
                    : > "$CLAUDE_CONFIG_DIR/auth-status-ran"
                    printf '%s\n' '{"loggedIn":false}'
                    exit 1
                fi
                IFS= read -r input || exit 2
                case "$input" in
                    *'"request_id":"models"'*'"subtype":"initialize"'*) ;;
                    *) exit 3 ;;
                esac
                printf '%s\n' '__FRAME__'
                # A successful stream-json initialize keeps the connection alive.
                # Deliberately stale or error fixtures still exercise end-of-stream.
                if [ '__KEEP_OPEN__' = 'yes' ]; then
                    IFS= read -r ignored || :
                fi
                """.Replace("__FRAME__", frame, StringComparison.Ordinal)
                    .Replace("__KEEP_OPEN__", expected == ProviderHealth.ReadyWithUnknownLogin ? "yes" : "no",
                        StringComparison.Ordinal));
            var instance = new ProviderInstanceInfo("fixture", ProviderDriverKind.Claude, "Claude", "", false,
                false, [], new(BinaryPath: binary, HomePath: root.FullName, ServerUrl: "https://gateway.example.invalid"));
            var setup = new ProviderSetup(root.FullName);
            var result = await ExecutableFixture.RunAsync(() => setup.DetectAsync(instance, ""));
            Assert.True(expected == result.Health,
                $"Expected {expected}; received {result.Health}. {result.Detail}");
            Assert.False(result.Instance.IsAuthenticated);
            Assert.False(File.Exists(authStatusMarker));
            Assert.Equal(models, result.Instance.Models.Count);
            if (models > 0) Assert.Equal("startup-fixture", Assert.Single(result.Instance.Models).Id);
        }
        finally { root.Delete(recursive: true); }
    }
}
