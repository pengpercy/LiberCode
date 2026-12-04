using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private static string ModelOrderKey(string instanceId) => $"composer.modelOrder:{instanceId}";

    public IReadOnlyList<string> ReadModelOrder(string instanceId)
    {
        if (ReadSetting(ModelOrderKey(instanceId)) is not { } raw) return [];
        try
        {
            return JsonSerializer.Deserialize(raw, ModelOrderingJson.Default.StringArray)?
                .Where(id => !string.IsNullOrWhiteSpace(id)).ToArray() ?? [];
        }
        catch (JsonException) { return []; }
    }

    public void WriteModelOrder(string instanceId, IReadOnlyList<string> order) =>
        WriteSetting(ModelOrderKey(instanceId), JsonSerializer.Serialize(
            order.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray(),
            ModelOrderingJson.Default.StringArray));
}

[JsonSerializable(typeof(string[]))]
internal partial class ModelOrderingJson : JsonSerializerContext;
