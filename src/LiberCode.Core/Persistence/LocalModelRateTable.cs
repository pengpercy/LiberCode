using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LiberCode.Core.Persistence;

/// <summary>User-entered local reference rates, not a provider price list or invoice.</summary>
public sealed record LocalModelRate(string ModelId, decimal Input, decimal Output, decimal? CacheRead, decimal? CacheWrite);

public static class LocalModelRateTable
{
    public const string SettingKey = "desktop.usage.local-model-rates.v1";
    public const int MaxRows = 128;
    private const int MaxRawLength = 128 * 1024;
    private const decimal MaxRate = 1_000_000m;

    public static bool TryRate(string? text, bool optional, out decimal? rate)
    {
        rate = null;
        // The editor delivers an overflow sentinel, so a clipped valid
        // prefix cannot become a rate after whitespace trimming.
        if (text is { Length: > 24 }) return false;
        text = text?.Trim() ?? "";
        if (text.Length == 0) return optional;
        var decimalPoint = text.IndexOf('.');
        if (decimalPoint >= 0 && text.Length - decimalPoint - 1 > 12) return false;
        if (text.Length > 24 || !char.IsAsciiDigit(text[0]) || !char.IsAsciiDigit(text[^1]) ||
            text.Any(c => !char.IsAsciiDigit(c) && c != '.') ||
            !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ||
            !ValidRate(value)) return false;
        rate = value;
        return true;
    }

    public static bool ValidModelId(string? model) => model is not null && model.Length is > 0 and <= 256 && model == model.Trim() &&
        !model.Any(c => char.IsControl(c) || char.IsSurrogate(c) || char.GetUnicodeCategory(c) is
            UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    private static bool ValidRate(decimal value) => value is >= 0 and <= MaxRate &&
        ((decimal.GetBits(value)[3] >> 16) & 0xff) <= 12;
    private static bool Valid(LocalModelRate row) => ValidModelId(row.ModelId) && ValidRate(row.Input) &&
        ValidRate(row.Output) && (row.CacheRead is null || ValidRate(row.CacheRead.Value)) &&
        (row.CacheWrite is null || ValidRate(row.CacheWrite.Value));

    public static bool TryRead(string? raw, out IReadOnlyList<LocalModelRate> rates)
    {
        rates = [];
        if (raw is null) return true;
        if (raw.Length > MaxRawLength) return false;
        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (!ExactKeys(root, ["revision", "rates"]) ||
                root.GetProperty("revision").ValueKind != JsonValueKind.String ||
                !Guid.TryParseExact(root.GetProperty("revision").GetString(), "N", out _) ||
                root.GetProperty("rates") is not { ValueKind: JsonValueKind.Array } array ||
                array.GetArrayLength() > MaxRows) return false;
            var rows = new List<LocalModelRate>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in array.EnumerateArray())
            {
                if (!ExactKeys(item, ["model", "input", "output", "cacheRead", "cacheWrite"]) ||
                    item.GetProperty("model") is not { ValueKind: JsonValueKind.String } model ||
                    model.GetString() is not { } id || !ids.Add(id) ||
                    !ReadRate(item.GetProperty("input"), false, out var input) ||
                    !ReadRate(item.GetProperty("output"), false, out var output) ||
                    !ReadRate(item.GetProperty("cacheRead"), true, out var read) ||
                    !ReadRate(item.GetProperty("cacheWrite"), true, out var write)) return false;
                var row = new LocalModelRate(id, input!.Value, output!.Value, read, write);
                if (!Valid(row)) return false;
                rows.Add(row);
            }
            rates = rows.OrderBy(row => row.ModelId, StringComparer.Ordinal).ToArray();
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException) { return false; }

        static bool ExactKeys(JsonElement element, string[] keys)
        {
            if (element.ValueKind != JsonValueKind.Object) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
                if (!keys.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name)) return false;
            return seen.Count == keys.Length;
        }
        static bool ReadRate(JsonElement value, bool optional, out decimal? rate)
        {
            rate = null;
            if (optional && value.ValueKind == JsonValueKind.Null) return true;
            // Do not let JsonElement decimal conversion round an over-precise
            // or subnormal token to zero. Validate its exact invariant lexeme.
            return value.ValueKind == JsonValueKind.Number && TryRate(value.GetRawText(), optional, out rate);
        }
    }

    /// <summary>Exact raw compare-and-swap with a fresh revision, including the empty registry.
    /// An absent no-op does not create a setting and a malformed prior registry is never overwritten.</summary>
    public static bool TrySave(SqliteOrchestrationEngine store, string? expectedRaw, IReadOnlyList<LocalModelRate> proposed,
        out string? committedRaw)
    {
        committedRaw = expectedRaw;
        if (proposed.Count > MaxRows || proposed.Any(row => row is null || !Valid(row)) ||
            proposed.Select(row => row.ModelId).Distinct(StringComparer.Ordinal).Count() != proposed.Count ||
            !TryRead(expectedRaw, out var original)) return false;
        var ordered = proposed.OrderBy(row => row.ModelId, StringComparer.Ordinal).ToArray();
        if (original.SequenceEqual(ordered)) return string.Equals(store.ReadSetting(SettingKey), expectedRaw, StringComparison.Ordinal);
        var next = Encode(ordered);
        if (next.Length > MaxRawLength || !store.TryTransformSetting(SettingKey, current =>
            string.Equals(current, expectedRaw, StringComparison.Ordinal) ? next : null, timeoutSeconds: 1)) return false;
        committedRaw = next;
        return true;
    }

    private static string Encode(IEnumerable<LocalModelRate> rows)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("revision", Guid.NewGuid().ToString("N"));
            writer.WriteStartArray("rates");
            foreach (var row in rows)
            {
                writer.WriteStartObject();
                writer.WriteString("model", row.ModelId);
                writer.WriteNumber("input", row.Input);
                writer.WriteNumber("output", row.Output);
                WriteOptional("cacheRead", row.CacheRead);
                WriteOptional("cacheWrite", row.CacheWrite);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
            void WriteOptional(string key, decimal? value)
            {
                if (value is { } number) writer.WriteNumber(key, number);
                else writer.WriteNull(key);
            }
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
