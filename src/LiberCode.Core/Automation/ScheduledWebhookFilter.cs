using System.Text.Json;

namespace LiberCode.Core.Automation;

public static class ScheduledWebhookFilter
{
    public static bool IsValid(string? filterPath, string? filterValue) =>
        IsEmpty(filterPath, filterValue) || TryParse(filterPath, filterValue, out _, out _);

    public static bool Matches(ScheduledWebhookEndpoint endpoint, JsonElement body)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (IsEmpty(endpoint.FilterPath, endpoint.FilterValue)) return true;
        if (!TryParse(endpoint.FilterPath, endpoint.FilterValue, out var path, out var expected)) return false;

        foreach (var segment in path)
        {
            if (body.ValueKind != JsonValueKind.Object) return false;
            JsonElement next = default;
            foreach (var property in body.EnumerateObject())
            {
                if (!property.NameEquals(segment)) continue;
                // A duplicate key is ambiguous and cannot meet an exact filter.
                if (next.ValueKind != JsonValueKind.Undefined) return false;
                next = property.Value;
            }
            body = next;
        }
        return Scalar(body) && JsonElement.DeepEquals(body, expected);
    }

    private static bool IsEmpty(string? path, string? value) =>
        (path is null or { Length: <= 256 }) && (value is null or { Length: <= 512 }) &&
        string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(value);

    private static bool TryParse(string? path, string? value, out string[] segments, out JsonElement scalar)
    {
        segments = [];
        scalar = default;
        if (path is not { Length: > 0 and <= 256 } || value is not { Length: > 0 and <= 512 }) return false;
        segments = path.Split('.');
        if (segments.Length > 8 || segments.Any(segment => segment.Length is 0 or > 64 ||
            segment.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))))
            return false;
        try
        {
            using var document = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 1 });
            if (!Scalar(document.RootElement)) return false;
            scalar = document.RootElement.Clone();
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static bool Scalar(JsonElement element) =>
        element.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True
            or JsonValueKind.False or JsonValueKind.Null;
}
