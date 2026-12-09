using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderKiroFxMuseParityTests
{
    [Fact]
    public async Task KiroPublishesT3ModelPresetsWithoutPromisingEffortForDefaultOrUnknownModels()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-kiro-options-");
        try
        {
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "kiro"), """
                #!/bin/sh
                case "$*" in
                  --version) echo 'kiro-cli 2.32.0';;
                  'whoami --format json') echo '{"accountType":"IdentityCenter"}';;
                  'chat --list-models --format json')
                    echo '{"default_model":"claude-opus-4.6","models":[{"model_id":"claude-opus-4.6"},{"model_id":"claude-opus-4.7"},{"model_id":"kimi-k3"},{"model_id":"unknown"}]}';;
                  *) exit 9;;
                esac
                """);
            var provider = new ProviderInstanceInfo("fixture", ProviderDriverKind.Kiro, "Fixture", "", false, false, [], new(BinaryPath: cli));
            var result = await new ProviderSetup(root.FullName).DetectAsync(provider, "");
            Assert.True(result.Instance.IsAuthenticated);
            var models = result.Instance.Models.ToDictionary(model => model.Id);
            Assert.Equal("claude-opus-4.6", Assert.Single(models["default"].Aliases!));
            Assert.Empty(models["default"].EffortLevels);
            Assert.Equal(["low", "medium", "high", "xhigh", "max"], models["claude-opus-4.7"].EffortLevels);
            Assert.Equal("xhigh", models["claude-opus-4.7"].DefaultEffort);
            Assert.Equal(["low", "high", "max"], models["kimi-k3"].EffortLevels);
            Assert.Empty(models["unknown"].EffortLevels);
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("accept")]
    [InlineData("reject")]
    [InlineData("wrong-session")]
    [InlineData("wrong-model")]
    public async Task KiroWritesEffortOnlyAfterMatchingNativeModelAdvertisement(string scenario)
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-kiro-negotiation-");
        try
        {
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "kiro"), $$$$$"""
                #!/bin/sh
                scenario='{{{{{scenario}}}}}'
                IFS= read -r request || exit 1
                echo '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
                IFS= read -r request || exit 2
                echo '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"kiro-session","configOptions":[{"id":"model","type":"select","currentValue":"old-model","options":[{"value":"kimi-k3"}]},{"id":"effortLevel","type":"select","currentValue":"low","options":[{"value":"max"}]}]}}'
                IFS= read -r request || exit 3
                case "$request" in *'"id":4'*'"configId":"model","value":"kimi-k3"'*) ;; *) exit 4;; esac
                echo '{"jsonrpc":"2.0","id":4,"result":{}}'
                IFS= read -r request || exit 5
                case "$request" in *'"id":5'*'"configId":"autopilot","value":"off"'*) ;; *) exit 6;; esac
                echo '{"jsonrpc":"2.0","id":5,"result":{}}'
                sleep 0.08
                model='kimi-k3'; session='kiro-session'
                [ "$scenario" != wrong-model ] || model='old-model'
                [ "$scenario" != wrong-session ] || session='other-session'
                printf '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"%s","update":{"sessionUpdate":"config_option_update","configOptions":[{"id":"model","type":"select","currentValue":"%s"},{"id":"effortLevel","type":"select","currentValue":"low","options":[{"value":"max"}]}]}}}\n' "$session" "$model"
                if [ "$scenario" = accept ] || [ "$scenario" = reject ]; then
                  IFS= read -r request || exit 7
                  case "$request" in *'"id":6'*'"configId":"effortLevel","value":"max"'*) ;; *) exit 8;; esac
                  if [ "$scenario" = accept ]; then
                    echo '{"jsonrpc":"2.0","id":6,"result":{}}'
                  else
                    echo '{"jsonrpc":"2.0","id":6,"error":{"code":-32602,"message":"not supported"}}'
                  fi
                fi
                IFS= read -r request || exit 9
                case "$request" in *'"method":"session/prompt"'*) ;; *) exit 10;; esac
                echo '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
                """);
            var request = Request(root.FullName, cli, ProviderDriverKind.Kiro, "kimi-k3", "max");
            var events = await RunAsync(request);
            Assert.DoesNotContain(events, item => item.Kind == ProviderStreamEventKind.Error);
            Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.Completed);
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("ask", false)]
    [InlineData("code", true)]
    public async Task FxAutoUsesNativeAutoOrLegacyCodeAndDoesNotSilentlyChooseAsk(string nativeMode, bool completed)
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-fx-autowiring-");
        try
        {
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fx"), $$$$$"""
                #!/bin/sh
                IFS= read -r request || exit 1
                echo '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
                IFS= read -r request || exit 2
                echo '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fx-session","configOptions":[{"id":"mode","category":"mode","type":"select","currentValue":"{{{{{nativeMode}}}}}","options":[{"value":"{{{{{nativeMode}}}}}"}]}]}}'
                IFS= read -r request || exit 3
                case "$request" in *'"method":"session/prompt"'*) printf '%s' invoked > "$0.sent";; *) exit 4;; esac
                echo '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
                """);
            var events = await RunAsync(Request(root.FullName, cli, ProviderDriverKind.Fx, "default", ""));
            Assert.Equal(completed, events.Any(item => item.Kind == ProviderStreamEventKind.Completed));
            Assert.Equal(completed, File.Exists(cli + ".sent"));
            Assert.Equal(!completed, events.Any(item => item.Kind == ProviderStreamEventKind.Error));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData(ProviderDriverKind.Kiro, "existing")]
    [InlineData(ProviderDriverKind.Fx, "existing")]
    [InlineData(ProviderDriverKind.Muse, "existing")]
    [InlineData(ProviderDriverKind.Muse, null)]
    public async Task ExactResumeWithoutBoundNativeSessionNeverStartsOrSends(ProviderDriverKind kind, string? native)
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-no-unknown-resume-");
        try
        {
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "cli"), """
                #!/bin/sh
                printf '%s' invoked > "$0.started"
                exit 9
                """);
            var events = await RunAsync(Request(root.FullName, cli, kind, "default", "") with
            {
                ResumeSessionId = native, RequireExactResume = native is null
            });
            Assert.Equal(ProviderStreamEventKind.Error, Assert.Single(events).Kind);
            Assert.False(File.Exists(cli + ".started"));
        }
        finally { root.Delete(true); }
    }

    private static ProviderTurnRequest Request(string workingDirectory, string binary, ProviderDriverKind kind, string model, string effort) =>
        new(workingDirectory, "fixture", new("fixture", kind, model, effort),
            RuntimeMode.Auto, InteractionMode.Default, new(binary, [], new Dictionary<string, string>()));

    private static async Task<List<ProviderStreamEvent>> RunAsync(ProviderTurnRequest request)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var events = new List<ProviderStreamEvent>();
        await foreach (var item in new ProviderRouter().Resolve(request.Selection.Driver)!.ExecuteTurnAsync(request, deadline.Token))
            events.Add(item);
        return events;
    }
}
