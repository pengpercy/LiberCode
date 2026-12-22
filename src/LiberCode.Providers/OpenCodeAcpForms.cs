using System.Globalization;
using System.Text.Json;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

/// <summary>OpenCode 2 forwards local native forms over ACP protocol 1.</summary>
internal sealed class OpenCodeAcpForms
{
    internal enum NumericKind { None, Number, Integer }

    internal sealed record Field(ProviderUserQuestionItem Question, IReadOnlyDictionary<string, string> Values,
        int Minimum, int Maximum, bool CanAttach, NumericKind Numeric = NumericKind.None, bool Boolean = false)
    {
        internal string? OtherFieldId { get; init; }
    }

    internal static Field[]? Read(JsonElement parameters) => Read(parameters, out _);

    internal static Field[]? Read(JsonElement parameters, out bool unsupportedUploadForm)
    {
        unsupportedUploadForm = false;
        if (parameters.Text("mode") != "form" || !SafeText(parameters.Text("message"), 256) ||
            parameters.Field("requestedSchema") is not { ValueKind: JsonValueKind.Object } schema ||
            schema.Text("type") != "object" || schema.Field("properties") is not { ValueKind: JsonValueKind.Object } properties ||
            schema.EnumerateObject().Any(item => item.Name is not ("type" or "properties" or "required" or "_meta")))
            return null;

        var required = new HashSet<string>(StringComparer.Ordinal);
        var requiredWire = schema.Field("required");
        if (requiredWire.ValueKind != JsonValueKind.Undefined)
        {
            if (requiredWire.ValueKind != JsonValueKind.Array || requiredWire.GetArrayLength() > 8) return null;
            foreach (var key in requiredWire.EnumerateArray())
                if (key.ValueKind != JsonValueKind.String || !required.Add(key.GetString()!)) return null;
        }
        var result = new List<Field>();
        var hasUnsupportedUploadField = false;
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in properties.EnumerateObject())
        {
            if (known.Count >= 8 || !SafeText(property.Name, 128) || !known.Add(property.Name)) return null;
            var field = property.Value;
            if (field.ValueKind != JsonValueKind.Object ||
                field.EnumerateObject().Any(item => item.Name is not
                    ("type" or "title" or "description" or "oneOf" or "enum" or "items" or "minItems" or "maxItems" or
                    "minLength" or "maxLength" or "default" or "_meta")))
                return null;
            var title = field.Text("title") ?? property.Name;
            var description = field.Text("description") is { Length: > 0 } detail ? detail : title;
            if (!SafeText(title, 256) || !SafeText(description, 4096)) return null;
            var kind = field.Text("type");
            if (kind == "array" && field.Field("items") is { ValueKind: JsonValueKind.Object } items &&
                items.Text("type") == "_upload")
            {
                if (items.EnumerateObject().Count() != 1 ||
                    field.EnumerateObject().Any(item => item.Name is not ("type" or "title" or "description" or "items" or "_meta")))
                    return null;
                // Only the schema discriminator is read. No field, question or
                // attachment authority is created for this unsupported form.
                hasUnsupportedUploadField = true;
                continue;
            }
            if (kind is "number" or "integer")
            {
                // Do not accept schema keywords that this native input cannot enforce.
                if (field.EnumerateObject().Any(item => item.Name is not ("type" or "title" or "description" or "_meta")))
                    return null;
                result.Add(new(new(property.Name, title, description, true, [], Required: required.Contains(property.Name)),
                    new Dictionary<string, string>(StringComparer.Ordinal), 0, 0, false,
                    kind == "integer" ? NumericKind.Integer : NumericKind.Number));
                continue;
            }
            if (kind == "boolean")
            {
                if (field.EnumerateObject().Any(item => item.Name is not ("type" or "title" or "description" or "_meta")))
                    return null;
                result.Add(new(new(property.Name, title, description, false,
                        Array.AsReadOnly<ProviderUserQuestionOption>([new("true", "Yes"), new("false", "No")]),
                        Required: required.Contains(property.Name)),
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["true"] = "true", ["false"] = "false" },
                    0, 0, false, Boolean: true));
                continue;
            }
            if (kind is not ("string" or "array")) return null;
            var multiple = kind == "array";
            var choices = multiple ? field.Field("items").Field("anyOf") : field.Field("oneOf");
            var literalValues = multiple ? field.Field("items").Field("enum") : field.Field("enum");
            if (choices.ValueKind != JsonValueKind.Undefined && literalValues.ValueKind != JsonValueKind.Undefined) return null;
            if (multiple && (field.Field("items").ValueKind != JsonValueKind.Object ||
                field.Field("items").EnumerateObject().Any(item => item.Name is not ("type" or "anyOf" or "enum")) ||
                choices.ValueKind == JsonValueKind.Undefined && literalValues.ValueKind == JsonValueKind.Undefined)) return null;

            var display = new List<ProviderUserQuestionOption>();
            var native = new Dictionary<string, string>(StringComparer.Ordinal);
            if (choices.ValueKind != JsonValueKind.Undefined || literalValues.ValueKind != JsonValueKind.Undefined)
            {
                var named = choices.ValueKind != JsonValueKind.Undefined;
                var options = named ? choices : literalValues;
                if (options.ValueKind != JsonValueKind.Array || options.GetArrayLength() is < 1 or > 16) return null;
                var entries = new List<(string Label, string Value, string Description)>();
                var values = new HashSet<string>(StringComparer.Ordinal);
                foreach (var option in options.EnumerateArray())
                {
                    var value = named ? option.Text("const") : option.ValueKind == JsonValueKind.String ? option.GetString() : null;
                    var label = named ? option.Text("title") ?? value : value;
                    var note = named ? option.Text("description") ?? "" : "";
                    var emptyLiteral = !multiple && !named && value == "";
                    if (emptyLiteral)
                    {
                        // The card selects a nonblank displayed label; the exact enum value stays empty.
                        // A literal option named "" collides and is rejected by TryAdd below.
                        if (field.EnumerateObject().Any(item => item.Name is not ("type" or "title" or "description" or "enum" or "_meta")))
                            return null;
                        label = "\"\"";
                    }
                    if ((!emptyLiteral && !SafeText(value, 256)) || !SafeText(label, 256) ||
                        note.Length > 2048 || LooksSensitive(note) || !values.Add(value!)) return null;
                    entries.Add((label!, value!, note));
                }
                var labels = new HashSet<string>(entries.Select(entry => entry.Label), StringComparer.Ordinal);
                if (labels.Count != entries.Count)
                {
                    if (!named || entries.Select(entry => (entry.Label, entry.Description)).Distinct().Count() != entries.Count)
                        return null;
                    // Only titled choices may share presentation labels. Derive stable
                    // IDs that cannot alias any label or raw wire value in this question.
                    labels.UnionWith(values);
                    var index = 0;
                    foreach (var entry in entries)
                    {
                        string id;
                        do { id = "#acp-choice-" + (index++).ToString(CultureInfo.InvariantCulture); }
                        while (!labels.Add(id));
                        native.Add(id, entry.Value);
                        display.Add(new(entry.Label, entry.Description) { SelectionId = id });
                    }
                }
                else
                {
                    foreach (var entry in entries)
                    {
                        native.Add(entry.Label, entry.Value);
                        display.Add(new(entry.Label, entry.Description));
                    }
                }
            }
            var isRequired = required.Contains(property.Name);
            if (!TryCount(field, multiple ? "minItems" : "minLength", isRequired && multiple ? 1 : 0,
                    multiple ? 16 : 8192, out var minimum) ||
                !TryCount(field, multiple ? "maxItems" : "maxLength", multiple ? display.Count : 8192,
                    multiple ? 16 : 8192, out var maximum) || minimum > maximum) return null;
            var freeText = !multiple && native.Count == 0;
            result.Add(new(new(property.Name, title, description, freeText, display.AsReadOnly(), multiple, isRequired),
                native, minimum, maximum, freeText && field.Field("maxLength").ValueKind == JsonValueKind.Undefined));
        }
        if (!required.IsSubsetOf(known)) return null;
        unsupportedUploadForm = hasUnsupportedUploadField;
        return !unsupportedUploadForm && result.Count > 0 ? FoldOptionalChoiceCompanions(result, properties) : null;
    }

    // Only fold after the complete schema has passed the original validation.
    // Keep constrained, required, ambiguous or specially annotated fields
    // independent: their original answer/attachment semantics must survive.
    private static Field[] FoldOptionalChoiceCompanions(List<Field> fields, JsonElement properties)
    {
        var byId = fields.ToDictionary(field => field.Question.Id, StringComparer.Ordinal);
        var pairs = new List<(string Choice, string Companion)>();
        foreach (var field in fields)
        {
            var question = field.Question;
            if (question.Required || question.Multiple || question.AllowsOther || field.Boolean ||
                field.Numeric != NumericKind.None || field.Values.Count == 0 ||
                question.Options.Any(option => option.SelectionId is not null) ||
                !SimpleString(properties.GetProperty(question.Id), choice: true))
                continue;
            var named = new[] { question.Id + "__other", question.Id + "_other" }
                .Where(byId.ContainsKey).ToArray();
            if (named is not [var name] || !byId.TryGetValue(name, out var companion) ||
                // A double-underscore name could also belong to a primary ending in underscore.
                (name.EndsWith("__other", StringComparison.Ordinal) && byId.ContainsKey(name[..^6]) && byId.ContainsKey(name[..^7])) ||
                companion.Question.Required || companion.Question.Multiple || !companion.Question.AllowsOther ||
                companion.Numeric != NumericKind.None || companion.Boolean || companion.Values.Count != 0 ||
                !SimpleString(properties.GetProperty(name), choice: false))
                continue;
            pairs.Add((question.Id, name));
        }

        // One companion must have one possible primary. For example q_
        // and q would both otherwise claim q__other.
        var unique = pairs.GroupBy(pair => pair.Companion, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).Select(group => group.Single()).ToArray();
        var foldedIds = unique.Select(pair => pair.Companion).ToHashSet(StringComparer.Ordinal);
        var choices = unique.ToDictionary(pair => pair.Choice, pair => pair.Companion, StringComparer.Ordinal);
        return fields.Where(field => !foldedIds.Contains(field.Question.Id))
            .Select(field => choices.TryGetValue(field.Question.Id, out var other)
                ? field with { Question = field.Question with { AllowsOther = true }, OtherFieldId = other, CanAttach = false }
                : field).ToArray();

        static bool SimpleString(JsonElement schema, bool choice)
        {
            if (schema.Text("type") != "string") return false;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in schema.EnumerateObject())
            {
                if (!keys.Add(entry.Name)) return false;
                if (entry.Name == "type") continue;
                if (entry.Name is "title" or "description")
                {
                    if (entry.Value.ValueKind != JsonValueKind.String) return false;
                    continue;
                }
                if (!choice || entry.Name is not ("oneOf" or "enum")) return false;
                if (entry.Name == "oneOf" && (entry.Value.ValueKind != JsonValueKind.Array ||
                    entry.Value.EnumerateArray().Any(option =>
                    option.ValueKind != JsonValueKind.Object ||
                    option.EnumerateObject().Any(part => part.Name is not ("const" or "title" or "description")) ||
                    option.EnumerateObject().Select(part => part.Name).Distinct(StringComparer.Ordinal).Count() !=
                        option.EnumerateObject().Count()))) return false;
            }
            return choice == (keys.Contains("oneOf") || keys.Contains("enum"));
        }
    }

    // Keep the exact decimal value instead of serializing a rounded double.
    // The double check only rejects values outside the upstream finite-number range.
    internal static bool TryReadNumber(string value, NumericKind kind, out string number)
    {
        number = value.Trim();
        if (number.Length == 0 || number[0] is not ('-' or >= '0' and <= '9')) return false;
        // Reject non-ASCII (including malformed UTF-16) before constructing a JSON document.
        foreach (var character in number)
            if (character is not (>= '0' and <= '9' or '-' or '+' or '.' or 'e' or 'E')) return false;
        try
        {
            using var parsed = JsonDocument.Parse(number);
            return parsed.RootElement.ValueKind == JsonValueKind.Number &&
                parsed.RootElement.TryGetDouble(out var finite) && double.IsFinite(finite) &&
                (kind != NumericKind.Integer || IsMathematicalInteger(number));
        }
        catch (JsonException) { return false; }
    }

    private static bool IsMathematicalInteger(ReadOnlySpan<char> number)
    {
        var exponentMark = number.IndexOfAny('e', 'E');
        var mantissa = exponentMark < 0 ? number : number[..exponentMark];
        var exponent = 0;
        if (exponentMark >= 0)
        {
            var digits = number[(exponentMark + 1)..];
            if (!int.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
                exponent = digits[0] == '-' ? int.MinValue : int.MaxValue;
        }
        var point = mantissa.IndexOf('.');
        var fractionalDigits = point < 0 ? 0 : mantissa.Length - point - 1;
        var trailingZeros = 0;
        for (var i = mantissa.Length - 1; i >= 0; i--)
        {
            if (mantissa[i] == '0') trailingZeros++;
            else if (mantissa[i] is >= '1' and <= '9')
                return (long)fractionalDigits - exponent <= trailingZeros;
        }
        return true; // Every representation of zero is integral.
    }

    private static bool TryCount(JsonElement field, string name, int defaultValue, int limit, out int value)
    {
        var property = field.Field(name);
        if (property.ValueKind == JsonValueKind.Undefined) { value = defaultValue; return true; }
        value = -1;
        return property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out value) && value >= 0 && value <= limit;
    }

    private static bool SafeText(string? value, int limit) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= limit && !LooksSensitive(value);

    private static bool LooksSensitive(string value) =>
        new[] { "password", "passphrase", "secret", "token", "api-key", "api key", "api_key", "credential", "private key" }
            .Any(word => value.Contains(word, StringComparison.OrdinalIgnoreCase));

    private readonly Lock _gate = new();
    private readonly HashSet<string> _claimed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _revoked = new(StringComparer.Ordinal);
    private ProviderUserQuestion? _active;
    private bool _ended;

    internal bool Claim(string id)
    {
        lock (_gate) return !_ended && !_revoked.Contains(id) && _claimed.Count < 4096 && _claimed.Add(id);
    }

    internal bool Activate(ProviderUserQuestion question)
    {
        lock (_gate)
        {
            if (!CanReply(question.WireId)) return false;
            _active = question;
            return true;
        }
    }

    internal bool CanReply(string id)
    {
        lock (_gate) return !_ended && !_revoked.Contains(id);
    }

    internal void Retire(ProviderUserQuestion question)
    {
        lock (_gate)
        {
            question.Retire();
            if (ReferenceEquals(_active, question)) _active = null;
        }
    }

    internal void Observe(JsonElement frame)
    {
        lock (_gate)
        {
            if (frame.IsResponse(3))
            {
                _ended = true;
                _active?.Retire();
                return;
            }
            if (frame.Text("method") == "$/cancel_request" &&
                FormatRpcId(frame.Field("params").Field("requestId")) is { } id)
            {
                if (_revoked.Count >= 4096) _ended = true;
                else _revoked.Add(id);
                if (_ended || _active?.WireId == id) _active?.Retire();
            }
        }
    }
}
