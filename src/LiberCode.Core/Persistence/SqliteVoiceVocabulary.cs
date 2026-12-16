using LiberCode.Core.Composer;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public bool TryWriteVoiceVocabulary(string? expected, string value)
    {
        if (LocalDictationVocabulary.Read(value) is null) return false;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = expected is null
            ? "INSERT INTO app_settings (key, value) VALUES ($key, $value) ON CONFLICT(key) DO NOTHING;"
            : "UPDATE app_settings SET value = $value WHERE key = $key AND value = $expected;";
        cmd.Parameters.AddWithValue("$key", LocalDictationVocabulary.SettingKey);
        cmd.Parameters.AddWithValue("$value", value);
        if (expected is not null) cmd.Parameters.AddWithValue("$expected", expected);
        return cmd.ExecuteNonQuery() == 1;
    }
}
