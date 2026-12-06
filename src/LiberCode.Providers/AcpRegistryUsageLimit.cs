using System.Text.Json;
using LiberCode.Contracts;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

internal static class AcpRegistryUsageLimit
{
    // Mistral Vibe's application-level prompt error. The separate
    // _session/retrying notification is progress, not a final limit.
    internal static ProviderUsageLimit? ReadPromptError(ProviderDriverKind kind, string? agentId, JsonElement frame)
    {
        if (kind != ProviderDriverKind.AcpRegistry || agentId != "mistral-vibe" ||
            frame.Text("jsonrpc") != "2.0" || !frame.IsResponse(3)) return null;
        var code = frame.Field("error").Field("code");
        return code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var value) && value == -31001
            ? new ProviderUsageLimit(null) : null;
    }
}
