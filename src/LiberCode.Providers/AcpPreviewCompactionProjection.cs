using System.Runtime.InteropServices;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

/// <summary>Passive ACP v2 compaction state for the current correlated turn.</summary>
internal sealed class AcpPreviewCompactionProjection
{
    private const int MaximumTrackedItems = 128;
    private const int MaximumIdCharacters = 256;
    private const string Label = "Compact context";
    private readonly Dictionary<string, bool> _finished = new(StringComparer.Ordinal);

    internal ProviderStreamEvent? Observe(JsonElement update)
    {
        if (update.Text("sessionUpdate") != "compaction_update") return null;
        var status = update.Text("status");
        if (status is not ("in_progress" or "completed" or "failed")) return null;
        var rawId = update.Field("compactionId");
        if (rawId.ValueKind != JsonValueKind.String ||
            JsonMarshal.GetRawUtf8Value(rawId).Length > MaximumIdCharacters * 6 + 2 ||
            rawId.GetString() is not { Length: > 0 and <= MaximumIdCharacters } id ||
            string.IsNullOrWhiteSpace(id) || id.Any(char.IsControl)) return null;

        var terminal = status != "in_progress";
        if (_finished.TryGetValue(id, out var finished))
        {
            if (finished || !terminal) return null;
        }
        else if (_finished.Count >= MaximumTrackedItems)
            return null;

        _finished[id] = terminal;
        return new(terminal ? ProviderStreamEventKind.ToolCallCompleted : ProviderStreamEventKind.ToolCallStarted,
            Label, ActivityId: "acp-compaction:" + id, Activity: ActivityKind.Tool, ToolFailed: status == "failed");
    }
}
