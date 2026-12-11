using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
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
        NativeDesktopRecoversBadDeviceCatalog();

        bool Visible(string id) => settings.VisibleProviders.Select(row => row.Instance.InstanceId)
            .SequenceEqual([id]);
        static ProviderInstanceInfo Provider(string id, string host) => new(id, ProviderDriverKind.Codex, "Fixture",
            "", false, false, [], new(RemoteHost: host));
    }

    private static void NativeDesktopRecoversBadDeviceCatalog()
    {
        const string key = "providers.devices";
        const string malformed = " { not a fixture JSON document ";
        var fixture = Directory.CreateTempSubdirectory("libercode-device-catalog-");
        try
        {
            var database = Path.Combine(fixture.FullName, "devices.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var other = new SqliteOrchestrationEngine(database);
            store.WriteSetting(key, malformed);

            CheckDesktop(vm =>
            {
                Require(vm.Settings.ProviderDevices is [{ Host: "" }],
                    "a corrupt local catalog cannot hide the default local device");
                Require(other.ReadSetting(key) == "[]" && other.ReadSetting(Backup(malformed)) == malformed,
                    "the native desktop quarantines the exact bad catalog before replacing it with an empty list");
            });

            const string invalidEntries = "[null]";
            other.WriteSetting(key, invalidEntries);
            var readOnly = typeof(SqliteOrchestrationEngine).GetMethod("ReadProviderDeviceCatalog", [typeof(bool)])!;
            Require(readOnly.Invoke(other, [false]) is IReadOnlyList<ProviderDevice> { Count: 0 } &&
                other.ReadSetting(key) == invalidEntries && other.ReadSetting(Backup(invalidEntries)) is null,
                "the scheduled worker's read-only device load does not rewrite a malformed catalog");
            CheckDesktop(_ => Require(store.ReadSetting(key) == "[]" && store.ReadSetting(Backup(invalidEntries)) == invalidEntries &&
                store.ReadSetting(Backup(malformed)) == malformed,
                "malformed entries are preserved separately without replacing prior quarantine data"));

            var valid = JsonSerializer.Serialize(new List<ProviderDevice> { new("registered-fixture.invalid", "Local fixture device") },
                LiberCodeJsonContext.Default.ListProviderDevice);
            other.WriteSetting(key, valid);
            const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            var recover = typeof(SqliteOrchestrationEngine).GetMethod("QuarantineProviderDevices", privateInstance)!;
            Require(!(bool)recover.Invoke(store, [malformed])! && other.ReadSetting(key) == valid,
                "another connection's new well-formed list wins over a stale recovery observation");
            CheckDesktop(vm => Require(vm.Settings.ProviderDevices.Any(device => device.Host == "registered-fixture.invalid") &&
                store.ReadSetting(key) == valid && store.ReadSetting(Backup(valid)) is null,
                "valid registrations are reconstructed without quarantine or rewriting them"));

            // Fail only the backup insert in a disposable database. The
            // original catalog must survive a rolled-back reset transaction.
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
            connection.Open();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    CREATE TRIGGER fail_one_quarantine BEFORE INSERT ON app_settings
                    WHEN NEW.key LIKE 'providers.devices.quarantine:%'
                    BEGIN
                        SELECT RAISE(ABORT, 'fixture cannot store quarantine');
                    END;
                    """;
                command.ExecuteNonQuery();
            }
            const string unwritable = "{ another broken fixture ";
            other.WriteSetting(key, unwritable);
            CheckDesktop(vm => Require(vm.Settings.ProviderDevices is [{ Host: "" }] &&
                other.ReadSetting(key) == unwritable && other.ReadSetting(Backup(unwritable)) is null,
                "a failed quarantine leaves the entire original row intact and keeps the desktop usable"));

            void CheckDesktop(Action<MainWindowViewModel> check)
            {
                var vm = new MainWindowViewModel(store);
                try { check(vm); }
                finally
                {
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(vm, []);
                }
            }
        }
        finally { fixture.Delete(recursive: true); }

        static string Backup(string raw) =>
            "providers.devices.quarantine:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }
}
