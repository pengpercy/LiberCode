using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpPreviewEffortTests
{
    [Theory]
    [InlineData("thought_level")]
    [InlineData("thinking")]
    public void ReportsObservedEffortOnlyForDefaultAndActiveModels(string category)
    {
        using var session = JsonDocument.Parse("""
            {"configOptions":[
              {"configId":"model","category":"model","type":"select","currentValue":"active",
                "options":[{"value":"active","name":"Active"},{"value":"other","name":"Other"}]},
              {"configId":"thought","category":"__CATEGORY__","type":"select","currentValue":"low",
                "options":[{"value":"low","name":"Low"},{"group":"large","name":"Large","options":[{"value":"high","name":"High"}]}]}
            ]}
            """.Replace("__CATEGORY__", category, StringComparison.Ordinal));
        var models = ProviderSetup.ReadAcpPreviewModels(session.RootElement, supportsPictures: true);
        Assert.Equal(["default", "active", "other"], models.Select(m => m.Id));
        Assert.All(models, item => Assert.True(item.SupportsImageInput));
        Assert.All(models.Take(2), item =>
        {
            Assert.Equal(["low", "high"], item.EffortLevels);
            Assert.Equal("low", item.DefaultEffort);
            Assert.Equal("High", item.EffortOptions![1].Label);
        });
        Assert.Empty(models[2].EffortLevels);
    }

    [Theory]
    [InlineData("target", 2, true)]
    [InlineData("wrong-session", 2, false)]
    [InlineData("wrong-model", 2, false)]
    [InlineData("target", 1, false)]
    public async Task LivePickerNegotiatesOnlyInAnEmptyExactModelSession(string result, int version, bool usable)
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("libercode-acp-v2-effort-picker-");
        try
        {
            var root = dir.FullName;
            await File.WriteAllTextAsync(Path.Combine(root, "agent"), """
                read_line() { IFS= read -r record || exit 0; printf '%s\n' "$record" > "$1"; }
                model() {
                  printf '%s%s%s' '{"configId":"model","category":"model","type":"select","currentValue":"' "$1" '","options":[{"value":"portable","name":"Portable"},{"value":"target","name":"Target"}]}'
                }
                read_line initialize
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":__VERSION__,"info":{"name":"fixture","version":"1"},"capabilities":{"session":{}}}}'
                read_line new
                printf '%s%s%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"empty-picker","configOptions":[' "$(model portable)" ']}}'
                read_line change
                result=__RESULT__
                active=target
                owner=empty-picker
                if [ "$result" = wrong-model ]; then active=portable; fi
                if [ "$result" = wrong-session ]; then owner=unrelated; fi
                printf '%s%s%s%s%s\n' '{"jsonrpc":"2.0","id":3,"result":{"sessionId":"' "$owner" '","configOptions":[' "$(model "$active")" ',{"configId":"effort","category":"thinking","type":"select","currentValue":"high","options":[{"value":"high","name":"High"}]}]}}'
                read_line unexpected
                """.Replace("__VERSION__", version.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
                    .Replace("__RESULT__", result, StringComparison.Ordinal) + "\n");
            var launch = new ProviderLaunch("/bin/sh", ["agent"], new Dictionary<string, string>());
            var model = new ModelDescriptor("target", "Target", ProviderDriverKind.AcpRegistry, [], "");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var observed = await ProviderSetup.ReadAcpPreviewModelOptionsAsync(launch, model, root, deadline.Token);

            if (usable)
            {
                var selected = Assert.IsType<ModelDescriptor>(observed);
                Assert.Equal("high", selected.DefaultEffort);
                Assert.Equal("High", Assert.Single(selected.EffortOptions!).Label);
            }
            else Assert.Null(observed);
            using var init = Read("initialize");
            Assert.Equal(2, init.RootElement.GetProperty("params").GetProperty("protocolVersion").GetInt32());
            if (version == 2)
            {
                using var setup = Read("new");
                Assert.Equal("session/new", setup.RootElement.GetProperty("method").GetString());
                using var change = Read("change");
                Assert.Equal("session/set_config_option", change.RootElement.GetProperty("method").GetString());
                Assert.Equal("empty-picker", change.RootElement.GetProperty("params").GetProperty("sessionId").GetString());
            }
            else Assert.False(File.Exists(Path.Combine(root, "new")));
            Assert.False(File.Exists(Path.Combine(root, "unexpected")));
            JsonDocument Read(string file) => JsonDocument.Parse(File.ReadAllText(Path.Combine(root, file)));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("good", true, true)]
    [InlineData("already-selected", false, true)]
    [InlineData("not-advertised", false, false)]
    [InlineData("duplicate-id", false, false)]
    [InlineData("duplicate-category", false, false)]
    [InlineData("wrong-value", true, false)]
    [InlineData("changed-model", true, false)]
    [InlineData("foreign", true, false)]
    [InlineData("error", true, false)]
    public async Task EffortMustBelongToTheSelectedModelAndBeConfirmedBeforeAnyPrompt(
        string scenario, bool sentEffort, bool sentPrompt)
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("libercode-acp-v2-effort-");
        try
        {
            var root = dir.FullName;
            await File.WriteAllTextAsync(Path.Combine(root, "agent"), """
                scenario=__SCENARIO__
                read_line() { IFS= read -r record || exit 0; printf '%s\n' "$record" > "$1"; }
                model() {
                  printf '%s%s%s' '{"configId":"model","category":"model","type":"select","currentValue":"' "$1" '","options":[{"value":"portable","name":"Portable"},{"value":"target","name":"Target"}]}'
                }
                effort() {
                  printf '%s%s%s%s%s%s%s' '{"configId":"' "$1" '","category":"thought_level","type":"select","currentValue":"' "$2" '","options":[{"value":"low","name":"Low"},{"value":"' "$3" '","name":"Other"}]}'
                }
                read_line init
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":2,"info":{"name":"fixture","version":"1"},"capabilities":{"session":{}}}}'
                read_line setup
                printf '%s%s%s%s%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"owned","configOptions":[' "$(model portable)" ',' "$(effort old-effort low medium)" ']}}'
                read_line model
                case "$scenario" in
                  already-selected) choices=$(effort new-effort high high) ;;
                  not-advertised) choices=$(effort new-effort low medium) ;;
                  duplicate-id) choices="$(effort model low high)" ;;
                  duplicate-category) choices="$(effort new-effort low high),$(effort another-effort low high)" ;;
                  *) choices=$(effort new-effort low high) ;;
                esac
                printf '%s%s%s%s%s\n' '{"jsonrpc":"2.0","id":4,"result":{"configOptions":[' "$(model target)" ',' "$choices" ']}}'
                case "$scenario" in
                  good|wrong-value|changed-model|foreign|error)
                    read_line effort
                    if [ "$scenario" = error ]; then
                      printf '%s\n' '{"jsonrpc":"2.0","id":6,"error":{"code":-32602}}'
                    else
                      current_model=target
                      current_effort=high
                      response_session=owned
                      if [ "$scenario" = wrong-value ]; then current_effort=low; fi
                      if [ "$scenario" = changed-model ]; then current_model=portable; fi
                      if [ "$scenario" = foreign ]; then response_session=other; fi
                      printf '%s%s%s%s%s%s%s\n' '{"jsonrpc":"2.0","id":6,"result":{"sessionId":"' "$response_session" '","configOptions":[' "$(model "$current_model")" ',' "$(effort new-effort "$current_effort" high)" ']}}'
                    fi
                    ;;
                esac
                read_line prompt
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"messageId":"accepted"}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"owned","update":{"sessionUpdate":"user_message","messageId":"accepted","content":[]}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"owned","update":{"sessionUpdate":"state_update","state":"running"}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"owned","update":{"sessionUpdate":"state_update","state":"idle","stopReason":"end_turn"}}}'
                """.Replace("__SCENARIO__", scenario, StringComparison.Ordinal) + "\n");
            var request = new ProviderTurnRequest(root, "hello", new("fixture", ProviderDriverKind.AcpRegistry, "target", "high"),
                RuntimeMode.FullAccess, InteractionMode.Default, new("/bin/sh", ["agent"], new Dictionary<string, string>()),
                new(AcpV2Preview: true));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var events = new List<ProviderStreamEvent>();
            await foreach (var evt in new AcpClientDriver(ProviderDriverKind.AcpRegistry).ExecuteTurnAsync(request, deadline.Token))
                events.Add(evt);

            AssertSelect("model", "model", "target", 4);
            Assert.Equal(sentEffort, File.Exists(Path.Combine(root, "effort")));
            if (sentEffort) AssertSelect("effort", "new-effort", "high", 6);
            Assert.Equal(sentPrompt, File.Exists(Path.Combine(root, "prompt")));
            Assert.Equal(sentPrompt ? ProviderStreamEventKind.Completed : ProviderStreamEventKind.Error, events[^1].Kind);

            void AssertSelect(string logfile, string optionId, string choice, int requestId)
            {
                using var wire = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, logfile)));
                Assert.Equal("session/set_config_option", wire.RootElement.GetProperty("method").GetString());
                Assert.Equal(requestId, wire.RootElement.GetProperty("id").GetInt32());
                var parameters = wire.RootElement.GetProperty("params");
                Assert.Equal("owned", parameters.GetProperty("sessionId").GetString());
                Assert.Equal(optionId, parameters.GetProperty("configId").GetString());
                Assert.Equal("id", parameters.GetProperty("type").GetString());
                Assert.Equal(choice, parameters.GetProperty("value").GetString());
            }
        }
        finally { dir.Delete(recursive: true); }
    }
}
