using LiberCode.Contracts;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ExecutionEnvironmentRouteTests
{
    private static ProviderInstanceInfo Provider(string id, ProviderDriverKind driver, string host = "") =>
        new(id, driver, id, "", true, true, [], new ProviderConfiguration(RemoteHost: host));

    private static readonly ModelSelection Selected = new("chosen", ProviderDriverKind.Claude, "opus", "medium");
    private static readonly ProviderDevice Local = new("", "Local");

    [Theory]
    [InlineData(null)]
    [InlineData("workspace-a")]
    public void ExplicitRemoteInstanceNeverFallsBackToLocalWhenHostDisappears(string? projectHost)
    {
        var remote = Provider("chosen", ProviderDriverKind.Claude, "workspace-a");
        var local = Provider("other", ProviderDriverKind.Claude);
        var sameIdDifferentDriver = Provider("chosen", ProviderDriverKind.Codex);
        var result = ExecutionEnvironmentRoute.Resolve(Selected, projectHost, [sameIdDifferentDriver, remote, local],
            [Local, new("workspace-b", "Different environment")]);

        Assert.Equal(ExecutionEnvironmentError.EnvironmentMissing, result.Error);
        Assert.Null(result.Provider);
    }

    [Fact]
    public void MissingExactProviderDoesNotFallBackToOtherInstanceOrDriver()
    {
        var result = ExecutionEnvironmentRoute.Resolve(Selected, null,
            [Provider("other", ProviderDriverKind.Claude), Provider("chosen", ProviderDriverKind.Codex)], [Local]);

        Assert.Equal(ExecutionEnvironmentError.ProviderMissing, result.Error);
        Assert.Null(result.Provider);
    }

    [Fact]
    public void ExplicitRemoteProjectWillNotUseLocalProviderWithMatchingInstanceIdentity()
    {
        var result = ExecutionEnvironmentRoute.Resolve(Selected, "workspace-a",
            [Provider("chosen", ProviderDriverKind.Claude)], [Local, new("workspace-a", "Configured")]);

        Assert.Equal(ExecutionEnvironmentError.HostMismatch, result.Error);
        Assert.Null(result.Provider);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("workspace-a", null)]
    [InlineData("workspace-a", "workspace-a")]
    public void ReturnsOnlyTheCorrectInstanceOnTheSelectedKnownHost(string host, string? projectHost)
    {
        var provider = Provider("chosen", ProviderDriverKind.Claude, host);
        var result = ExecutionEnvironmentRoute.Resolve(Selected, projectHost,
            [Provider("chosen", ProviderDriverKind.Codex), provider], [Local, new("workspace-a", "Configured")]);

        Assert.Equal(ExecutionEnvironmentError.None, result.Error);
        Assert.Same(provider, result.Provider);
    }

    [Fact]
    public void RegistrationReplacedWhileLaunchWasPreparingCannotReuseIdenticalHostAlias()
    {
        var provider = Provider("chosen", ProviderDriverKind.Claude, "workspace-a");
        var initial = new ProviderDevice("workspace-a", "Device A");
        var replacement = new ProviderDevice(initial.Host, initial.Label);
        Assert.Equal(initial, replacement);
        Assert.NotSame(initial, replacement);

        var prepared = ExecutionEnvironmentRoute.Resolve(Selected, "workspace-a", [provider], [Local, initial]);
        var absent = ExecutionEnvironmentRoute.Resolve(Selected, "workspace-a", [provider], [Local]);
        var current = ExecutionEnvironmentRoute.Resolve(Selected, "workspace-a", [provider], [Local, replacement]);
        Assert.Equal(ExecutionEnvironmentError.EnvironmentMissing, absent.Error);
        Assert.Equal(ExecutionEnvironmentError.None, current.Error);
        Assert.False(prepared.IsSameRegistration(absent));
        Assert.False(prepared.IsSameRegistration(current));

        var fresh = ExecutionEnvironmentRoute.Resolve(Selected, "workspace-a", [provider], [Local, replacement]);
        Assert.True(current.IsSameRegistration(fresh));
    }

    [Fact]
    public void ProviderRouteEditRevokesOnlyThatInstanceEvenIfItSharesADevice()
    {
        var device = new ProviderDevice("shared-host", "Shared");
        var chosen = Provider("chosen", ProviderDriverKind.Claude, device.Host);
        var peer = chosen with { InstanceId = "peer" };
        var local = Provider("local", ProviderDriverKind.Claude);
        ModelSelection peerSelection = Selected with { InstanceId = peer.InstanceId };
        ModelSelection localSelection = Selected with { InstanceId = local.InstanceId };
        ProviderInstanceInfo[] inventory = [chosen, peer, local];
        var prepared = Resolve(Selected, inventory);
        var peerPrepared = Resolve(peerSelection, inventory);
        var localPrepared = Resolve(localSelection, inventory);

        Assert.False(prepared.IsSameRegistration(peerPrepared));
        var changed = chosen with { Configuration = chosen.Configuration! with { RemoteWorkingDirectory = "/other-checkout" } };
        var peerRefreshed = peer with { IsAuthenticated = false, DisplayName = "Updated label" };
        ProviderInstanceInfo[] refreshed = [peerRefreshed, changed, local with { Subtitle = "Renamed" }];
        var changedRoute = Resolve(Selected, refreshed);
        Assert.Same(device, changedRoute.Registration);
        Assert.False(prepared.IsSameRegistration(changedRoute));
        Assert.True(peerPrepared.IsSameRegistration(Resolve(peerSelection, refreshed)));
        Assert.True(localPrepared.IsSameRegistration(Resolve(localSelection, refreshed)));

        ExecutionEnvironmentRoute Resolve(ModelSelection selection, ProviderInstanceInfo[] providers) =>
            ExecutionEnvironmentRoute.Resolve(selection, null, providers, [Local, device]);
    }

    [Fact]
    public void ReregisteringOneDeviceDoesNotRevokeAnotherDeviceOrLocal()
    {
        var first = new ProviderDevice("remote-a", "First");
        var second = new ProviderDevice("remote-b", "Second");
        var replaced = new ProviderDevice(first.Host, first.Label);
        ProviderInstanceInfo[] inventory =
        [
            Provider("chosen", ProviderDriverKind.Claude, first.Host),
            Provider("other", ProviderDriverKind.Claude, second.Host),
            Provider("local", ProviderDriverKind.Claude)
        ];
        var originalDevices = new[] { Local, first, second };
        var refreshedDevices = new[] { second, Local, replaced };

        foreach (var (instance, remainsValid) in new[] { ("chosen", false), ("other", true), ("local", true) })
        {
            var selection = Selected with { InstanceId = instance };
            var before = ExecutionEnvironmentRoute.Resolve(selection, null, inventory, originalDevices);
            var after = ExecutionEnvironmentRoute.Resolve(selection, null, inventory, refreshedDevices);
            Assert.Equal(ExecutionEnvironmentError.None, before.Error);
            Assert.Equal(ExecutionEnvironmentError.None, after.Error);
            Assert.Equal(remainsValid, before.IsSameRegistration(after));
        }
    }

    [Fact]
    public void UnrelatedInventoryChangesPreserveExistingRegistrationButCannotRetargetToLocal()
    {
        var provider = Provider("chosen", ProviderDriverKind.Claude, "workspace-a");
        var device = new ProviderDevice("workspace-a", "Device A");
        var prepared = ExecutionEnvironmentRoute.Resolve(Selected, null, [provider], [Local, device]);
        var unrelated = ExecutionEnvironmentRoute.Resolve(Selected, null, [provider], [Local, new("extra", "Other"), device]);
        var moved = ExecutionEnvironmentRoute.Resolve(Selected, null, [Provider("chosen", ProviderDriverKind.Claude)], [Local, device]);
        Assert.True(prepared.IsSameRegistration(unrelated));
        Assert.False(prepared.IsSameRegistration(moved));
    }
}
