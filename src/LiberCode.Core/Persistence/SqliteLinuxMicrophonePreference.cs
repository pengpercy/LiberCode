using LiberCode.Core.Composer;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    /// <summary>Reads the exact raw preference for an explicit edit CAS; reading never changes it.</summary>
    public string? ReadLinuxMicrophonePreference() => ReadSetting(LinuxMicrophonePreferences.SettingKey);

    /// <summary>Records an explicit user selection without overwriting a newer preference.</summary>
    public string? TryWriteLinuxMicrophonePreference(string? expected, string requested)
    {
        if (LinuxMicrophonePreferences.RenewForWrite(requested, expected) is not { } value) return null;
        using var connection = OpenConnection();
        using var change = connection.CreateCommand();
        change.CommandText = expected is null
            ? "INSERT INTO app_settings (key,value) VALUES ($key,$value) ON CONFLICT(key) DO NOTHING;"
            : "UPDATE app_settings SET value=$value WHERE key=$key AND value=$expected COLLATE BINARY;";
        change.Parameters.AddWithValue("$key", LinuxMicrophonePreferences.SettingKey);
        change.Parameters.AddWithValue("$value", value);
        if (expected is not null) change.Parameters.AddWithValue("$expected", expected);
        return change.ExecuteNonQuery() == 1 ? value : null;
    }
}
