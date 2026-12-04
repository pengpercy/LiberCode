using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderCapabilityMatrixTests
{
    [Theory]
    [InlineData(ProviderDriverKind.AcpRegistry, "", false, RuntimeMode.ApprovalRequired, InteractionMode.Default, false, "无法保证所选审批模式")]
    [InlineData(ProviderDriverKind.OpenCode, "", false, RuntimeMode.AutoAcceptEdits, InteractionMode.Default, false, "无法保证所选审批模式")]
    [InlineData(ProviderDriverKind.Antigravity, "", false, RuntimeMode.Auto, InteractionMode.Plan, false, "没有可验证的计划模式")]
    [InlineData(ProviderDriverKind.Antigravity, "", false, RuntimeMode.Auto, InteractionMode.Default, true, "无法执行受限委派会话")]
    [InlineData(ProviderDriverKind.Cursor, "sdk", true, RuntimeMode.Auto, InteractionMode.Default, false, "只支持本地会话")]
    [InlineData(ProviderDriverKind.Cursor, "sdk", false, RuntimeMode.ApprovalRequired, InteractionMode.Default, false, "无法执行所选权限模式")]
    [InlineData(ProviderDriverKind.Cursor, "cli", false, RuntimeMode.Auto, InteractionMode.Default, false, "只支持显式完全访问")]
    [InlineData(ProviderDriverKind.Pi, "", false, RuntimeMode.FullAccess, InteractionMode.Plan, false, "仅能在完全访问的普通会话中运行")]
    public async Task UnsupportedPermissionCombinationsAreRejectedBeforeAnyProviderCanRun(ProviderDriverKind driver,
        string loginMethod, bool remote, RuntimeMode runtime, InteractionMode interaction, bool delegated, string reason)
    {
        // No executable, script, account, or transport is installed by this fixture.
        // A regression into launch cannot run the provider or satisfy this denial assertion.
        var absentExecutable = Path.Combine(Path.GetTempPath(), "libercode-no-provider-" + Guid.NewGuid().ToString("N"));
        var request = new ProviderTurnRequest(Path.GetTempPath(), "Synthetic prompt",
            new("fixture", driver, "same-model", ""), runtime, interaction,
            new(absentExecutable, [], new Dictionary<string, string>()),
            new(LoginMethod: loginMethod, RemoteHost: remote ? "fixture-device" : ""),
            IsDelegated: delegated);
        var adapter = new ProviderRouter().Resolve(driver)!;
        var observed = new List<ProviderStreamEvent>();
        await foreach (var item in adapter.ExecuteTurnAsync(request)) observed.Add(item);
        var denied = Assert.Single(observed);
        Assert.Equal(ProviderStreamEventKind.Error, denied.Kind);
        Assert.Contains(reason, denied.Text);
        Assert.DoesNotContain(absentExecutable, denied.Text);
    }

    [Theory]
    [InlineData(ProviderDriverKind.AcpRegistry, "{}", null, true)]
    [InlineData(ProviderDriverKind.Antigravity, """{"agentCapabilities":{"promptCapabilities":{"image":false}}}""", false, true)]
    [InlineData(ProviderDriverKind.AcpRegistry, """{"agentCapabilities":{"promptCapabilities":{"image":true}}}""", true, true)]
    [InlineData(ProviderDriverKind.Codex, """{"model":"same-model","inputModalities":["text"]}""", false, false)]
    [InlineData(ProviderDriverKind.Codex, """{"model":"same-model"}""", null, false)]
    public void CapabilityFromOneInstanceCannotAuthorizeAnUnverifiedSibling(ProviderDriverKind driver,
        string payload, bool? advertisedImage, bool requiresLiveOptions)
    {
        using var json = JsonDocument.Parse(payload);
        var advertised = driver == ProviderDriverKind.Codex
            ? ProviderSetup.ReadCodexCatalogModel(json.RootElement)?.SupportsImageInput
            : AcpClientDriver.ReadImageCapability(json.RootElement);
        Assert.Equal(advertisedImage, advertised);

        var model = new ModelDescriptor("same-model", "Twin model label", driver, [], "");
        var current = new ProviderInstanceInfo("current", driver, "Twin provider", "", true, true,
            [model with { SupportsImageInput = advertised }], new(RemoteHost: "first-device"));
        var sibling = current with { InstanceId = "sibling", Models = [model], Configuration = new(RemoteHost: "second-device") };
        var selected = new ModelSelection(sibling.InstanceId, driver, model.Id, "high", "priority");
        var siblingRegistration = new ProviderDevice("second-device", "Second");
        var firstRegistration = new ProviderDevice("first-device", "First");

        var wrongMachine = ExecutionEnvironmentRoute.Resolve(selected, "first-device", [current, sibling], [firstRegistration, siblingRegistration]);
        Assert.Equal(ExecutionEnvironmentError.HostMismatch, wrongMachine.Error);
        Assert.Null(wrongMachine.Provider);
        var missingSibling = ExecutionEnvironmentRoute.Resolve(selected, null, [current], [firstRegistration]);
        Assert.Equal(ExecutionEnvironmentError.ProviderMissing, missingSibling.Error);
        var correctRoute = ExecutionEnvironmentRoute.Resolve(selected, "second-device", [current, sibling], [firstRegistration, siblingRegistration]);
        Assert.Same(sibling, correctRoute.Provider);
        Assert.Null(Assert.Single(correctRoute.Provider!.Models).SupportsImageInput);
        Assert.False(ComposerProviderLock.Allows(selected, current.InstanceId, driver, preparing: true));

        var unverified = ComposerModelOptionPolicy.OptionsUnknown(driver, hasLiveOptions: false);
        Assert.Equal(requiresLiveOptions, unverified);
        if (unverified)
        {
            var effective = ComposerModelOptionPolicy.ForDispatch(selected, unverified);
            Assert.Empty(effective.Effort);
            Assert.Null(effective.ServiceTier);
            Assert.Equal(effective, ComposerModelOptionPolicy.ForPersistence(effective,
                selected with { InstanceId = current.InstanceId }, unverified));
        }
    }
}
