using System.Text.Json;
using LiberCode.Contracts;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

internal static class ClaudeTokenAccounting
{
    // Javascript's maximum exact integer: the frozen T3 transport also parses numbers as doubles.
    private const long Maximum = 9_007_199_254_740_991;

    public static ClaudeTurnUsage Report(JsonElement result, bool hasSubagents, bool completed, bool crossedSteer)
    {
        var data = result.Field("usage");
        var input = Read(data, "input_tokens");
        var cached = Read(data, "cache_read_input_tokens");
        var created = Read(data, "cache_creation_input_tokens");
        var output = Read(data, "output_tokens");
        if (input is null && cached is null && created is null && output is null ||
            result.Text("subtype") != "success" && !(input > 0 || cached > 0 || created > 0 || output > 0))
            return new(ClaudeUsageStatus.Unavailable, hasSubagents);

        var countsValid = Optional(data, "cache_read_input_tokens", cached) &&
                          Optional(data, "cache_creation_input_tokens", created);
        var sum = input is { } baseInput && countsValid ? baseInput + (cached ?? 0) + (created ?? 0) : (long?)null;
        if (sum > Maximum) sum = null;
        var thinking = Read(data.Field("output_tokens_details"), "thinking_tokens");
        var status = !crossedSteer && completed && result.Text("subtype") == "success" && sum is not null && output is not null
            ? ClaudeUsageStatus.Complete : ClaudeUsageStatus.Partial;
        return new(status, hasSubagents, sum, cached, created, output,
            thinking is { } reasoning && output is { } bound ? Math.Min(reasoning, bound) : null);
    }

    private static bool Optional(JsonElement data, string key, long? count) =>
        count is not null || data.Field(key).ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;

    private static long? Read(JsonElement data, string key)
    {
        var field = data.Field(key);
        if (field.ValueKind != JsonValueKind.Number || !field.TryGetDouble(out var number) ||
            !double.IsFinite(number) || number < 0 || number > Maximum) return null;
        var integer = (long)number;
        return number - integer >= .5d ? integer + 1 : integer;
    }
}
