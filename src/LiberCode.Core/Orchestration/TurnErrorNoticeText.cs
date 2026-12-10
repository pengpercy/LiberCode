using System.Text.Json;

namespace LiberCode.Core.Orchestration;

/// <summary>Passive formatting for an existing failed-turn notice. Does not change its stored detail.</summary>
public static class TurnErrorNoticeText
{
    public static string? Display(string? raw)
    {
        // Parse only a bounded small object. Plain text, unrecognized shapes
        // and oversized notices are left exactly as they were before.
        if (raw is null || raw.Length > 32_768 || !raw.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal))
            return raw;

        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String &&
                message.GetString() is { } readable && !string.IsNullOrWhiteSpace(readable))
                return readable;
        }
        catch (JsonException) { /* Not a structured notice. */ }

        return raw;
    }
}
