using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public IReadOnlyList<string> ReadHiddenProviderModels(string instanceId) =>
        ReadModelPreferenceList($"composer.hiddenModels:{instanceId}");

    public void WriteHiddenProviderModels(string instanceId, IReadOnlyList<string> ids) =>
        WriteModelPreferenceList($"composer.hiddenModels:{instanceId}", ids);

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
