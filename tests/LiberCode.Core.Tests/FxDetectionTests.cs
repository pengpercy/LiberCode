using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class FxDetectionTests
{
    [Fact]
    public async Task BackendCanAuthenticateWhenDefaultIsSignedOut()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-fx-detection-");
        try
        {
            var path = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fx"), """
                #!/bin/sh
                [ "$MISE_OFFLINE" = '1' ] || exit 2
                case "$*" in
                  '--version') echo 'fx 0.0.14';;
                  'status --json')
                    if [ "$FX_PROVIDER" = codex ] && [ "$FX_MODEL" = default ]; then
                      echo '{"auth":"subscription"}'
                    else
                      echo '{"auth":"missing","model":"sample"}'
                    fi;;
                  'models --json')
                    [ "$FX_PROVIDER" = codex ] && [ "$FX_MODEL" = default ] || exit 3
                    printf '%s\n' '{"ids":["sample","other:model","sample"]}';;
                  *) exit 4;;
                esac
                """ + "\n");
            var provider = new ProviderInstanceInfo("fx", ProviderDriverKind.Fx, "fx", "", false, false, [], new(BinaryPath: path));
            var result = await new ProviderSetup(root.FullName).DetectAsync(provider, "");
            Assert.Equal(ProviderHealth.Ready, result.Health);
            Assert.Equal("0.0.14", result.Version);
            Assert.Contains("未登录", result.Detail);
            Assert.Equal(["Vercel AI Gateway"], result.DetailValues);
            Assert.Equal(["default", "codex:sample", "codex:other:model"], result.Instance.Models.Select(model => model.Id));
            Assert.All(result.Instance.Models, model => Assert.Equal("medium", model.DefaultEffort));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void NativeFxBackendIsRecognizedOnlyWhenAdvertised()
    {
        using var session = JsonDocument.Parse("""{"configOptions":[{"id":"provider","type":"select","currentValue":"gateway","options":[{"value":"codex"}]}]}""");
        Assert.Equal(("codex", "foo:bar"), AcpClientDriver.ResolveFxModelChoice(session.RootElement, "codex:foo:bar"));
        Assert.Equal((null, "foo:bar"), AcpClientDriver.ResolveFxModelChoice(session.RootElement, "foo:bar"));
    }
    [Fact]
    public async Task QualifiedModelSwitchesBackendBeforeModelAndEffort()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-fx-acp-");
        try
        {
            var path = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fx"), """
                #!/bin/sh
                [ "$*" = acp ] || exit 2
                IFS= read -r frame || exit 3
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
                IFS= read -r frame || exit 4
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fx-session","configOptions":[{"id":"provider","type":"select","currentValue":"gateway","options":[{"value":"codex","name":"Codex"}]}]}}'
                IFS= read -r frame || exit 5
                case "$frame" in *'"id":8'*'"configId":"provider","value":"codex"'*) ;; *) exit 6 ;; esac
                printf '%s\n' '{"jsonrpc":"2.0","id":8,"result":{"configOptions":[{"id":"provider","type":"select","currentValue":"codex"},{"id":"model","type":"select","currentValue":"previous"},{"id":"mode","category":"mode","type":"select","currentValue":"auto","options":[{"value":"auto"}]},{"id":"effort","type":"select","currentValue":"medium","options":[{"value":"high"}]}]}}'
                IFS= read -r frame || exit 7
                case "$frame" in *'"id":4'*'"configId":"model","value":"foo:bar"'*) ;; *) exit 8 ;; esac
                printf '%s\n' '{"jsonrpc":"2.0","id":4,"result":{}}'
                IFS= read -r frame || exit 9
                case "$frame" in *'"id":6'*'"configId":"effort","value":"high"'*) ;; *) exit 10 ;; esac
                printf '%s\n' '{"jsonrpc":"2.0","id":6,"result":{}}'
                IFS= read -r frame || exit 11
                case "$frame" in *'"method":"session/prompt"'*) ;; *) exit 12 ;; esac
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"stopReason":"end_turn"}}'
                """ + "\n");
            var request = new ProviderTurnRequest(root.FullName, "Continue",
                new("fixture", ProviderDriverKind.Fx, "codex:foo:bar", "high"),
                RuntimeMode.Auto, InteractionMode.Default, new(path, [], new Dictionary<string, string>()));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            List<ProviderStreamEvent> events = [];
            await foreach (var item in new ProviderRouter().Resolve(ProviderDriverKind.Fx)!.ExecuteTurnAsync(request, deadline.Token))
                events.Add(item);
            Assert.DoesNotContain(events, item => item.Kind == ProviderStreamEventKind.Error);
            Assert.Contains(events, item => item.Kind == ProviderStreamEventKind.Completed);
        }
        finally { root.Delete(true); }
    }

}
