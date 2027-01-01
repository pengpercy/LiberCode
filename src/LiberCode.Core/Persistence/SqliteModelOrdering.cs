using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiberCode.Core.Persistence;

// An exact observation is returned on a stale target; Applied=false never
// authorizes another toggle or a picker-selection side effect.
public sealed record HiddenModelPreferenceMutation(bool Applied, IReadOnlyList<string>? CurrentIds);

public sealed partial class SqliteOrchestrationEngine
{
    public IReadOnlyList<string> ReadHiddenProviderModels(string instanceId) =>
        ReadModelPreferenceList($"composer.hiddenModels:{instanceId}");

    public void WriteHiddenProviderModels(string instanceId, IReadOnlyList<string> ids) =>
        WriteModelPreferenceList($"composer.hiddenModels:{instanceId}", ids);

    private const int MaximumHiddenModelRawLength = 262_144;
    private const int MaximumHiddenModels = 2048;
    private const int MaximumHiddenModelIdLength = 512;

    // An explicit desired bit is merged against the latest exact list, not a
    // stale whole-list rewrite. No schema, provider or other setting changes.
    public HiddenModelPreferenceMutation SetHiddenProviderModel(string instanceId, string modelId,
        bool expectedHidden, bool desiredHidden)
    {
        if (string.IsNullOrEmpty(instanceId) || instanceId.Length > 128 ||
            !instanceId.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_') ||
            !ValidHiddenModelId(modelId)) return new(false, null);

        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT CASE WHEN typeof(value)='text' AND length(CAST(value AS BLOB)) <= $max THEN value END
                FROM app_settings WHERE key=$key;
                """;
            command.Parameters.AddWithValue("$key", $"composer.hiddenModels:{instanceId}");
            command.Parameters.AddWithValue("$max", MaximumHiddenModelRawLength);
            string? raw = null;
            using (var row = command.ExecuteReader())
            {
                // A missing row is the implicit empty preference. An invalid
                // stored type, oversized value or NULL is not missing.
                if (row.Read())
                {
                    if (row.IsDBNull(0)) return new(false, null);
                    raw = row.GetString(0);
                }
            }
            string[]? ids;
            try { ids = raw is null ? [] : JsonSerializer.Deserialize(raw, ModelOrderingJson.Default.StringArray); }
            catch (JsonException) { return new(false, null); }
            if (ids is null || ids.Length > MaximumHiddenModels ||
                ids.Any(id => id is null || !ValidHiddenModelId(id)) ||
                ids.Distinct(StringComparer.Ordinal).Count() != ids.Length) return new(false, null);
            var current = ids.Contains(modelId, StringComparer.Ordinal);
            // A stale target is an exact observation, not a new toggle.
            if (current != expectedHidden || current == desiredHidden ||
                desiredHidden && ids.Length == MaximumHiddenModels) return new(false, ids);
            var next = desiredHidden ? ids.Append(modelId).ToArray()
                : ids.Where(id => !string.Equals(id, modelId, StringComparison.Ordinal)).ToArray();
            var serialized = JsonSerializer.Serialize(next, ModelOrderingJson.Default.StringArray);
            if (Encoding.UTF8.GetByteCount(serialized) > MaximumHiddenModelRawLength) return new(false, ids);
            command.Parameters.Remove(command.Parameters["$max"]);
            command.CommandText = """
                INSERT INTO app_settings(key,value) VALUES($key,$value)
                ON CONFLICT(key) DO UPDATE SET value=excluded.value;
                """;
            command.Parameters.AddWithValue("$value", serialized);
            if (command.ExecuteNonQuery() != 1) return new(false, null);
            transaction.Commit();
            return new(true, next);
        }
    }

    private static bool ValidHiddenModelId(string? id) =>
        id is { Length: > 0 and <= MaximumHiddenModelIdLength } && !string.IsNullOrWhiteSpace(id) &&
        !id.Any(ch => char.IsControl(ch) || char.IsSurrogate(ch));

    private static string ModelOrderKey(string instanceId) => $"composer.modelOrder:{instanceId}";

    public IReadOnlyList<string> ReadModelOrder(string instanceId) => ReadModelPreferenceList(ModelOrderKey(instanceId));

    private IReadOnlyList<string> ReadModelPreferenceList(string key)
    {
        if (ReadSetting(key) is not { } raw) return [];
        try
        {
            return JsonSerializer.Deserialize(raw, ModelOrderingJson.Default.StringArray)?
                .Where(id => !string.IsNullOrWhiteSpace(id)).ToArray() ?? [];
        }
        catch (JsonException) { return []; }
    }

    public void WriteModelOrder(string instanceId, IReadOnlyList<string> order) =>
        WriteModelPreferenceList(ModelOrderKey(instanceId), order);

    private void WriteModelPreferenceList(string key, IReadOnlyList<string> order) =>
        WriteSetting(key, JsonSerializer.Serialize(
            order.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray(),
            ModelOrderingJson.Default.StringArray));
}

[JsonSerializable(typeof(string[]))]
internal partial class ModelOrderingJson : JsonSerializerContext;
