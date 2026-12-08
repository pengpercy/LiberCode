using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderSetupTests
{
    [Fact]
    public async Task ExecutableResolutionAcceptsWorkingSymlinksAndSkipsBrokenOnes()
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-provider-links-");
        try
        {
            var target = await ExecutableFixture.WriteAsync(Path.Combine(directory.FullName, "target"), "#!/bin/sh\n");
            var working = File.CreateSymbolicLink(Path.Combine(directory.FullName, "working"), target).FullName;
            var broken = File.CreateSymbolicLink(Path.Combine(directory.FullName, "broken"), Path.Combine(directory.FullName, "missing")).FullName;

            Assert.Equal(working, ProviderSetup.FindExecutable(ProviderDriverKind.Pi, working));
            Assert.Null(ProviderSetup.FindExecutable(ProviderDriverKind.Pi, broken));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void ClearingAnUnsetSecretDoesNotRequireAnExistingDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var secrets = new ProviderSecrets(directory);
        secrets.Write("claude", "");
        Assert.Equal("", secrets.Read("claude"));
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public async Task ConfiguredExecutableAndProfileAreUsedForBothProbeAndLogin()
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-provider-test-");
        try
        {
            var binary = Path.Combine(directory.FullName, "alternate claude");
            var profile = Path.Combine(directory.FullName, "claude profile");
            await ExecutableFixture.WriteAsync(binary, """
                #!/bin/sh
                [ "$CLAUDE_CONFIG_DIR" = "$(dirname "$0")/claude profile" ] || exit 3
                if [ "$1" = '--version' ]; then
                    printf '%s\n' 'Claude Code fixture'
                elif [ "$1 $2" = 'auth status' ]; then
                    exit 4
                else
                    read -r request
                    printf '%s\n' '{"type":"control_response","response":{"request_id":"models","response":{"models":[
                      {"value":"custom-claude","displayName":"Custom Claude","supportsEffort":true,"supportedEffortLevels":["low","high","xhigh","max","high","unknown"]},
                      {"value":"legacy-model","supportsEffort":false,"supportedEffortLevels":["high"]},
                      {"value":"unspecified-model"}
                    ]}}}' | tr -d '\n'
                    printf '\n'
                fi
                """);
            var instance = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.Claude) with
            {
                Configuration = new(BinaryPath: binary, HomePath: profile, LoginMethod: "console")
            };
            var setup = new ProviderSetup(directory.FullName);
            var detected = await setup.DetectAsync(instance, "");
            Assert.Equal(ProviderHealth.Ready, detected.Health);
            Assert.Equal(binary, detected.Executable);
            Assert.Collection(detected.Instance.Models,
                model =>
                {
                    Assert.Equal("custom-claude", model.Id);
                    Assert.Equal("Custom Claude", model.Label);
                    Assert.Equal(new[] { "default", "low", "high", "xhigh", "max" }, model.EffortLevels);
                    Assert.Equal("default", model.DefaultEffort);
                },
                model => Assert.Empty(model.EffortLevels),
                model => Assert.Empty(model.EffortLevels));
            var login = Assert.IsType<ProviderLaunch>(setup.CreateLogin(instance));
            Assert.Equal(binary, login.Executable);
            Assert.Equal(profile, login.Environment["CLAUDE_CONFIG_DIR"]);
            Assert.Equal(new[] { "auth", "login", "--console" }, login.Arguments);

            var invalidPath = instance with { Configuration = new(BinaryPath: Path.Combine(directory.FullName, "missing")) };
            var missing = await setup.DetectAsync(invalidPath, "");
            Assert.Equal(ProviderHealth.Missing, missing.Health);
            Assert.Empty(missing.Instance.Models);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ClaudeUsesManifestEffortsForKnownModelsAndReportedEffortsForGatewayModels()
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-claude-efforts-");
        try
        {
            var binary = Path.Combine(directory.FullName, "fixture-claude");
            await ExecutableFixture.WriteAsync(binary, """
                #!/bin/sh
                if [ "$1" = '--version' ]; then
                    printf '%s\n' '2.1.110 (Claude Code)'
                elif [ "$1 $2" = 'auth status' ]; then
                    printf '%s\n' '{"loggedIn":true}'
                else
                    read -r request
                    printf '%s\n' '{"type":"control_response","response":{"request_id":"models","response":{"models":[{"value":"default","displayName":"Default"},{"value":"sonnet","displayName":"Sonnet","resolvedModel":"claude-sonnet-4-6-20251117"},{"value":"gateway","displayName":"Gateway","supportsEffort":true,"supportedEffortLevels":["low","high","high"]},{"value":"no-reasoning","displayName":"No Reasoning","supportsEffort":false,"supportedEffortLevels":["high"]}]}}}'
                fi
                """);
            var instance = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.Claude) with
            {
                Configuration = new(BinaryPath: binary)
            };
            var models = (await new ProviderSetup(directory.FullName).DetectAsync(instance, "")).Instance.Models;
            var sonnet = Assert.Single(models, model => model.Id == "claude-sonnet-4-6-20251117");
            Assert.Contains("sonnet", sonnet.Aliases!);
            Assert.Equal(new[] { "low", "medium", "high", "max", "ultrathink" }, sonnet.EffortLevels);
            Assert.Equal("high", sonnet.DefaultEffort);
            var gateway = Assert.Single(models, model => model.Id == "gateway");
            Assert.Equal(new[] { "default", "low", "high" }, gateway.EffortLevels);
            Assert.Equal("default", gateway.DefaultEffort);
            Assert.Empty(Assert.Single(models, model => model.Id == "no-reasoning").EffortLevels);
            Assert.Empty(Assert.Single(models, model => model.Id == "claude-haiku-4-5").EffortLevels);
            Assert.DoesNotContain(models, model => model.Id is "default" or "claude-opus-4-7" or "claude-sonnet-4-6");
            Assert.Equal("claude-opus-4-6", models[0].Id);
            Assert.Equal(new[] { "gateway", "no-reasoning" }, models.TakeLast(2).Select(model => model.Id));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("claude-sonnet-4-6-20251117", "max", "Check the fixture", "high", "Check the fixture")]
    [InlineData("claude-opus-4-7", "xhigh", "Check the fixture", "max", "Check the fixture")]
    [InlineData("gateway", "default", "Check the fixture", null, "Check the fixture")]
    [InlineData("claude-sonnet-4-6", "ultrathink", "Check the fixture", null, "Ultrathink:\nCheck the fixture")]
    [InlineData("claude-sonnet-4-6", "ultrathink", "/compact", null, "/compact")]
    // Exact provider-wire vectors from T3 packages/shared/src/model.test.ts:125, :144, :155.
    [InlineData("claude-sonnet-4-6", "ultrathink", " /compact keep recent errors ", null, "/compact keep recent errors")]
    [InlineData("claude-sonnet-4-6", "ultrathink", " /review src/model.ts ", null, "/review src/model.ts")]
    [InlineData("claude-sonnet-4-6", "ultrathink", "/security-review", null, "/security-review")]
    [InlineData("claude-sonnet-4-6", "ultrathink", "/plugin:skill run", null, "/plugin:skill run")]
    [InlineData("claude-sonnet-4-6", "ultrathink", "/deploy.prod to staging", null, "/deploy.prod to staging")]
    [InlineData("claude-sonnet-4-6", "", "\n    if ready:\n        print(\"go\")\n\n", null, "    if ready:\n        print(\"go\")")]
    [InlineData("claude-sonnet-4-6", "ultrathink", "    if ready:\n        print(\"go\")", null, "Ultrathink:\n    if ready:\n        print(\"go\")")]
    [InlineData("claude-sonnet-4-6", "ultrathink", "  /compact\n  keep errors", null, "/compact\n  keep errors")]
    [InlineData("claude-sonnet-4-6", "", "\r\n  a:\r\n    b\r\n", null, "  a:\r\n    b")]
    [InlineData("claude-sonnet-4-6", "", "  one line  ", null, "one line")]
    [InlineData("claude-sonnet-4-6", "ultrathink", "Investigate this failure", null, "Ultrathink:\nInvestigate this failure")]
    [InlineData("claude-sonnet-4-6", "ultrathink", "/home/theo/app.ts crashed on load", null, "Ultrathink:\n/home/theo/app.ts crashed on load")]
    [InlineData("claude-sonnet-4-6", "ultrathink", "Ultrathink:\n    indented\n work", null, "Ultrathink:\n    indented\n work")]
    public async Task ClaudeSendsTheEffectiveReasoningTierOrPromptPrefix(string model, string effort, string prompt,
        string? expectedEffort, string expectedPrompt)
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-claude-wire-effort-");
        try
        {
            var binary = await ExecutableFixture.WriteAsync(Path.Combine(directory.FullName, "fixture-claude"), """
                #!/bin/sh
                printf '%s\n' "$@" > arguments
                IFS= read -r init || exit 2
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
                IFS= read -r input || exit 3
                printf '%s\n' "$input" > prompt
                printf '%s\n' '{"type":"result","result":"Okay"}'
                IFS= read -r extra || true
                """);
            var launch = new ProviderLaunch(binary, [], new Dictionary<string, string>());
            var request = new ProviderTurnRequest(directory.FullName, prompt, new("fixture", ProviderDriverKind.Claude, model, effort),
                RuntimeMode.Auto, InteractionMode.Default, launch);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var events = new List<ProviderStreamEvent>();
            await ExecutableFixture.RunAsync(async () =>
            {
                await foreach (var evt in new ClaudeCliDriver().ExecuteTurnAsync(request, timeout.Token))
                    events.Add(evt);
            });
            Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.Completed);
            var arguments = await File.ReadAllLinesAsync(Path.Combine(directory.FullName, "arguments"), timeout.Token);
            var effortIndex = Array.IndexOf(arguments, "--effort");
            if (expectedEffort is null) Assert.Equal(-1, effortIndex);
            else
            {
                Assert.True(effortIndex >= 0);
                Assert.Equal(expectedEffort, arguments[effortIndex + 1]);
            }
            using var input = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory.FullName, "prompt"), timeout.Token));
            Assert.Equal(expectedPrompt, input.RootElement.GetProperty("message").GetProperty("content")[0].GetProperty("text").GetString());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task AcpReadsOptionsForTheSelectedModel()
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-acp-model-options-");
        try
        {
            var binary = Path.Combine(directory.FullName, "agent");
            await ExecutableFixture.WriteAsync(binary, """
                #!/bin/sh
                IFS= read -r init || exit 2
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
                IFS= read -r session || exit 3
                printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture","configOptions":[{"id":"model","category":"model","currentValue":"one","options":[{"value":"one"},{"value":"two"}]}]}}'
                IFS= read -r model || exit 4
                case "$model" in *'"value":"two"'*) ;; *) exit 5 ;; esac
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"configOptions":[{"id":"thinking","category":"thought_level","currentValue":"medium","options":[{"value":"medium","name":"Balanced"},{"value":"high","name":"Deep"}]},{"id":"speed","category":"speed","currentValue":"normal","options":[{"value":"normal","name":"Normal"},{"value":"priority","name":"Priority"}]}]}}'
                """);
            var driver = ProviderDriverKind.AcpRegistry;
            var model = new ModelDescriptor("two", "Model Two", driver, [], "");
            var instance = new ProviderInstanceInfo("fixture", driver, "Fixture", "", true, true, [model], new(BinaryPath: binary));

            var updated = await new ProviderSetup(directory.FullName).ReadAcpModelOptionsAsync(instance, model, directory.FullName, "", CancellationToken.None);

            Assert.NotNull(updated);
            Assert.Equal(new[] { "medium", "high" }, updated.EffortLevels);
            Assert.Equal("medium", updated.DefaultEffort);
            Assert.Equal("Deep", updated.EffortOptions?.Last().Label);
            Assert.Equal("normal", updated.DefaultServiceTier);
            Assert.Equal("priority", updated.ServiceTiers?.Last().Id);
        }
        finally { directory.Delete(recursive: true); }
    }
}
