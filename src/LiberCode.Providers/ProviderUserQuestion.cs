using System.Text;
using System.Text.Json;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

public sealed record ProviderUserQuestionOption(string Label, string Description);
public sealed record ProviderUserQuestionItem(string Id, string Header, string Question, bool AllowsOther,
    IReadOnlyList<ProviderUserQuestionOption> Options, bool Multiple = false, bool Required = true);

/// <summary>A turn-scoped provider request. Answers are never attached to a stream event or persisted.</summary>
public sealed class ProviderUserQuestion
{
    private const int MaximumAnswer = 4096;
    private readonly Lock _sync = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _reply;
    private bool _retired;

    internal ProviderUserQuestion(string wireId, IReadOnlyList<ProviderUserQuestionItem> questions) =>
        (WireId, Questions) = (wireId, questions);

    internal string WireId { get; }
    public IReadOnlyList<ProviderUserQuestionItem> Questions { get; }
    public bool IsPending { get { lock (_sync) return !_ready.Task.IsCompleted; } }

    private bool OrderedAnswers { get; init; }

    public bool TryAnswer(IReadOnlyDictionary<string, string> answers) =>
        TryAnswer(answers.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)[pair.Value], StringComparer.Ordinal));

    public bool TryAnswer(IReadOnlyDictionary<string, IReadOnlyList<string>> answers)
    {
        if (answers.Count != Questions.Count) return false;
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WritePropertyName("answers");
            if (OrderedAnswers) json.WriteStartArray();
            else json.WriteStartObject();
            foreach (var question in Questions)
            {
                if (!answers.Any(pair => string.Equals(pair.Key, question.Id, StringComparison.Ordinal)) ||
                    !answers.TryGetValue(question.Id, out var values) || (values.Count == 0 && (question.Required || !question.Multiple)) ||
                    values.Count > (question.Multiple ? Math.Max(question.Options.Count, question.AllowsOther ? 1 : 0) : 1) ||
                    values.Distinct(StringComparer.Ordinal).Count() != values.Count ||
                    values.Any(answer => string.IsNullOrWhiteSpace(answer) || answer.Length > MaximumAnswer ||
                        answer.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) ||
                    values.Any(answer => !question.Options.Any(option => option.Label == answer)) && (!question.AllowsOther || values.Count != 1))
                    return false;

                if (OrderedAnswers) json.WriteStartArray();
                else
                {
                    json.WritePropertyName(question.Id);
                    json.WriteStartObject();
                    json.WriteStartArray("answers");
                }
                foreach (var answer in values) json.WriteStringValue(answer);
                json.WriteEndArray();
                if (!OrderedAnswers) json.WriteEndObject();
            }
            if (OrderedAnswers) json.WriteEndArray();
            else json.WriteEndObject();
            json.WriteEndObject();
        }
        lock (_sync)
        {
            if (_retired || _ready.Task.IsCompleted) return false;
            _reply = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            _ready.TrySetResult();
            return true;
        }
    }

    public bool TryCancel()
    {
        lock (_sync) return _ready.TrySetResult();
    }

    internal void Retire()
    {
        lock (_sync)
        {
            _retired = true;
            _reply = null;
            _ready.TrySetResult();
        }
    }

    internal async Task<string?> TakeAnswerAsync(CancellationToken ct)
    {
        await _ready.Task.WaitAsync(ct).ConfigureAwait(false);
        lock (_sync)
        {
            var reply = _reply;
            _reply = null;
            return reply;
        }
    }

    internal static bool TryParse(string wireId, JsonElement body, out ProviderUserQuestion? request, out string reason)
    {
        request = null;
        reason = "invalid";
        var input = body.Field("questions");
        if (!IsText(body.Text("itemId"), 256) || input.ValueKind != JsonValueKind.Array ||
            input.GetArrayLength() is < 1 or > 8) return false;
        var questions = new List<ProviderUserQuestionItem>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in input.EnumerateArray())
        {
            var secret = item.Field("isSecret").ValueKind;
            // A secret request never leaves this method, even if other fields are valid.
            if (secret == JsonValueKind.True)
            {
                reason = "secret";
                return false;
            }
            if (secret is not (JsonValueKind.False or JsonValueKind.Undefined)) return false;
            var id = item.Text("id");
            var header = item.Text("header");
            var question = item.Text("question");
            var other = item.Field("isOther").ValueKind;
            if (!IsText(id, 128) || !ids.Add(id!) || !IsText(header, 160) || !IsText(question, 4096) ||
                other is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Undefined)) return false;
            var options = new List<ProviderUserQuestionOption>();
            var inputOptions = item.Field("options");
            if (inputOptions.ValueKind == JsonValueKind.Array)
            {
                if (inputOptions.GetArrayLength() > 16) return false;
                var labels = new HashSet<string>(StringComparer.Ordinal);
                foreach (var option in inputOptions.EnumerateArray())
                {
                    var label = option.Text("label");
                    var description = option.Text("description") ?? "";
                    if (!IsText(label, 256) || !labels.Add(label!) || description.Length > 2048) return false;
                    options.Add(new(label!, description));
                }
            }
            else if (inputOptions.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) return false;
            if (options.Count == 0 && other != JsonValueKind.True) return false;
            questions.Add(new(id!, header!, question!, other == JsonValueKind.True, options.AsReadOnly()));
        }

        request = new(wireId, questions.AsReadOnly());
        reason = "";
        return true;
    }

    // OpenCode question.asked carries an explicit multiple flag; no other provider
    // gains multi-selection simply because its response happens to contain an array.
    internal static bool TryParseOpenCode(string wireId, JsonElement body, out ProviderUserQuestion? request)
    {
        request = null;
        var input = body.Field("questions");
        if (!IsText(wireId, 256) || input.ValueKind != JsonValueKind.Array ||
            input.GetArrayLength() is < 1 or > 8) return false;
        var questions = new List<ProviderUserQuestionItem>();
        foreach (var item in input.EnumerateArray())
        {
            var header = item.Text("header");
            var prompt = item.Text("question");
            var multiple = item.Field("multiple").ValueKind;
            var custom = item.Field("custom").ValueKind;
            var options = item.Field("options");
            if (!IsText(header, 160) || !IsText(prompt, 4096) ||
                item.Field("isSecret").ValueKind is not (JsonValueKind.False or JsonValueKind.Undefined) ||
                multiple is not (JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False) ||
                custom is not (JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False) ||
                options.ValueKind != JsonValueKind.Array || options.GetArrayLength() > 16) return false;
            var choices = new List<ProviderUserQuestionOption>();
            var labels = new HashSet<string>(StringComparer.Ordinal);
            foreach (var option in options.EnumerateArray())
            {
                var label = option.Text("label");
                var description = option.Text("description");
                if (!IsText(label, 256) || !labels.Add(label!) || description is null || description.Length > 2048) return false;
                choices.Add(new(label!, description));
            }
            // OpenCode's omitted custom flag defaults to allowing freeform input.
            var allowsOther = custom != JsonValueKind.False;
            if (choices.Count == 0 && !allowsOther) return false;
            questions.Add(new(questions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                header!, prompt!, allowsOther, choices.AsReadOnly(), multiple == JsonValueKind.True, Required: false));
        }

        request = new(wireId, questions.AsReadOnly()) { OrderedAnswers = true };
        return true;
    }

    private static bool IsText(string? text, int max) => text is { Length: > 0 } &&
        text.Length <= max && !string.IsNullOrWhiteSpace(text);
}
