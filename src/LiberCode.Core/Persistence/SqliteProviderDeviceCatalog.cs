using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const string ProviderDevicesSetting = "providers.devices";
    private const string QuarantinedProviderDevicesPrefix = "providers.devices.quarantine:";

    public IReadOnlyList<ProviderDevice> ReadProviderDeviceCatalog(bool quarantineMalformed = false)
    {
        var raw = ReadSetting(ProviderDevicesSetting);
        if (TryDecodeProviderDevices(raw, out var devices)) return devices;
        if (!quarantineMalformed || raw is null) return [];
        try
        {
            if (QuarantineProviderDevices(raw)) return [];
        }
        catch (SqliteException)
        {
            // Optional recovery must not erase the old catalog or prevent
            // using the local desktop if its database is currently locked.
            return [];
        }

        // A different connection may have repaired or replaced this record.
        return TryDecodeProviderDevices(ReadSetting(ProviderDevicesSetting), out devices) ? devices : [];
    }

    private static bool TryDecodeProviderDevices(string? raw, out IReadOnlyList<ProviderDevice> devices)
    {
        devices = [];
        if (string.IsNullOrEmpty(raw)) return true;
        try
        {
            if (JsonSerializer.Deserialize(raw, LiberCodeJsonContext.Default.ListProviderDevice) is not { } parsed ||
                parsed.Any(device => device is not { Host: not null, Label: not null }))
                return false;
            devices = parsed;
            return true;
        }
        catch (JsonException) { return false; }
    }

    private bool QuarantineProviderDevices(string raw)
    {
        if (TryDecodeProviderDevices(raw, out _)) return false;
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder(_connectionString)
        { DefaultTimeout = 1, Mode = SqliteOpenMode.ReadWrite }.ToString());
        connection.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE app_settings SET value = '[]'
            WHERE key = $key AND value = $raw COLLATE BINARY;
            """;
        var key = command.Parameters.AddWithValue("$key", ProviderDevicesSetting);
        command.Parameters.AddWithValue("$raw", raw);
        if (command.ExecuteNonQuery() != 1) return false;

        // Keep rejected data under the database's existing ownership, out of
        // the visible device catalog and out of diagnostic output.
        key.Value = QuarantinedProviderDevicesPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        command.CommandText = """
            INSERT INTO app_settings (key, value) VALUES ($key, $raw)
            ON CONFLICT(key) DO NOTHING;
            """;
        if (command.ExecuteNonQuery() == 0)
        {
            command.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
            if (!string.Equals(command.ExecuteScalar() as string, raw, StringComparison.Ordinal))
                return false;
        }
        transaction.Commit();
        return true;
    }
}
