using System.Text;
using System.Text.Json;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

public sealed record ProviderUserQuestionOption(string Label, string Description);
public sealed record ProviderUserQuestionItem(string Id, string Header, string Question, bool AllowsOther,
    IReadOnlyList<ProviderUserQuestionOption> Options);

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

    public bool TryAnswer(IReadOnlyDictionary<string, string> answers)
    {
        if (answers.Count != Questions.Count) return false;
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WritePropertyName("answers");
            json.WriteStartObject();
            foreach (var question in Questions)
            {
                if (!answers.Any(pair => string.Equals(pair.Key, question.Id, StringComparison.Ordinal)) ||
                    !answers.TryGetValue(question.Id, out var answer) || string.IsNullOrWhiteSpace(answer) ||
                    answer.Length > MaximumAnswer || answer.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ||
                    !question.AllowsOther && !question.Options.Any(option => option.Label == answer))
                    return false;

                json.WritePropertyName(question.Id);
                json.WriteStartObject();
                json.WriteStartArray("answers");
                json.WriteStringValue(answer);
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndObject();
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

    private static bool IsText(string? text, int max) => text is { Length: > 0 } &&
        text.Length <= max && !string.IsNullOrWhiteSpace(text);
}
