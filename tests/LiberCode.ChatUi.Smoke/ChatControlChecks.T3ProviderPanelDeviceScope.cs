using LiberCode.Contracts;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3ProviderPanelDeviceScope()
    {
        const string alpha = "alpha-provider-fixture.invalid";
        const string zeta = "zeta-provider-fixture.invalid";
        var unused = Path.Combine(Path.GetTempPath(), "unused-provider-panel-" + Guid.NewGuid().ToString("N"));
        var settings = new SettingsViewModel(
            [Provider("local", ""), Provider("alpha", alpha), Provider("zeta", zeta)],
            [], new ProviderSetup(unused), new ProviderSecrets(unused), []);
        settings.InitializeProviderDevices([new(zeta, "Same label"), new(alpha, "Same label")]);

        Require(settings.ProviderDeviceFilter?.Host == "" && Visible("local"),
            "a remote first in the synthetic registration list does not become the provider panel's default device");
        settings.ProviderDeviceFilter = settings.ProviderDevices.Single(device => device.Host == alpha);
        Require(Visible("alpha"), "the provider list follows the exact device despite identical display labels");
        settings.ProviderDeviceFilter = settings.ProviderDevices.Single(device => device.Host == zeta);
        Require(Visible("zeta"), "the second identically labeled device does not retain the previous provider rows");

        bool Visible(string id) => settings.VisibleProviders.Select(row => row.Instance.InstanceId)
            .SequenceEqual([id]);
        static ProviderInstanceInfo Provider(string id, string host) => new(id, ProviderDriverKind.Codex, "Fixture",
            "", false, false, [], new(RemoteHost: host));
    }
}
