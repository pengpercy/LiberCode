using System.Text;
using System.Text.Json;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

public sealed record ProviderUserQuestionOption(string Label, string Description)
{
    internal string? SelectionId { get; init; }
}
public sealed record ProviderUserQuestionItem(string Id, string Header, string Question, bool AllowsOther,
    IReadOnlyList<ProviderUserQuestionOption> Options, bool Multiple = false, bool Required = true);

/// <summary>A turn-scoped provider request. Answers are never attached to a stream event or persisted.</summary>
public sealed class ProviderUserQuestion
{
    private const int MaximumAnswer = 4096;
    private readonly Lock _sync = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _reply;
    private bool _acceptedAnswer;
    private bool _retired;
    private OpenCodeQuestionAttachments? _attachmentStore;
    private OpenCodeAcpForms.Field[]? _elicitation;
    private readonly List<OpenCodeQuestionAttachments.Snapshot> _attachments = [];
    private readonly List<OpenCodeQuestionAttachments.Snapshot> _setAsideAttachments = [];
    private int _imports;
    private bool _possiblyDelivered;

    internal ProviderUserQuestion(string wireId, IReadOnlyList<ProviderUserQuestionItem> questions) =>
        (WireId, Questions) = (wireId, questions);

    internal string WireId { get; }
    public IReadOnlyList<ProviderUserQuestionItem> Questions { get; }
    public bool IsPending { get { lock (_sync) return !_ready.Task.IsCompleted; } }

    // A transport may already have consumed or cleared the reply buffer.
    // Preserve whether an answer was ever accepted, independently of its bytes.
    internal bool IsClosedWithoutAcceptedAnswer
    {
        get { lock (_sync) return _ready.Task.IsCompleted && !_acceptedAnswer; }
    }

    // The desktop acquires and validates its SQLite write transaction before
    // calling this. The callback performs only the synchronous write/commit:
    // it does not open a connection, wait for a provider, or touch UI state.
    internal bool CommitSnoozeWhilePending(Func<bool> commit)
    {
        lock (_sync)
            return !_retired && !_ready.Task.IsCompleted && commit();
    }

    private bool OrderedAnswers { get; init; }

    public bool TryAnswer(IReadOnlyDictionary<string, string> answers) =>
        TryAnswer(answers.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)[pair.Value], StringComparer.Ordinal));

    public bool TryAnswer(IReadOnlyDictionary<string, IReadOnlyList<string>> answers)
    {
        lock (_sync)
        {
            if (_retired || _ready.Task.IsCompleted || _imports != 0) return false;
            if (!WriteAnswer(answers)) return false;
            _acceptedAnswer = true;
            // Only active files entered the reply. Discard the unsubmitted answer
            // before delivery, even if the eventual delivery outcome is unknown.
            ClearSetAsideAttachments();
            return true;
        }
    }

    private bool WriteAnswer(IReadOnlyDictionary<string, IReadOnlyList<string>> answers)
    {
        if (answers.Count != Questions.Count) return false;
        if (_elicitation is { } fields) return WriteOpenCodeElicitation(fields, answers);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WritePropertyName("answers");
            if (OrderedAnswers) json.WriteStartArray();
            else json.WriteStartObject();
            foreach (var question in Questions)
            {
                var files = _attachments.Where(file => file.QuestionId == question.Id).ToArray();
                if (!answers.Any(pair => string.Equals(pair.Key, question.Id, StringComparison.Ordinal)) ||
                    !answers.TryGetValue(question.Id, out var values) || (values.Count == 0 && files.Length == 0 && (question.Required || !question.Multiple)) ||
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
                // OpenCode's v1 reply is an ordered list of strings, not a message with file parts.
                // Separate the quoted attachment references from native option labels.
                if (files.Length > 0)
                {
                    if (files.Any(file => !SnapshotAvailable(file))) return false;
                    json.WriteStringValue(string.Join('\n', files.Select(file => file.Reference)));
                }
                json.WriteEndArray();
                if (!OrderedAnswers) json.WriteEndObject();
            }
            if (OrderedAnswers) json.WriteEndArray();
            else json.WriteEndObject();
            json.WriteEndObject();
        }
        _reply = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        _ready.TrySetResult();
        return true;
    }

    internal static ProviderUserQuestion? ParseOpenCodeElicitation(string wireId, JsonElement body, string root)
        => ParseOpenCodeElicitation(wireId, body, root, out _);

    internal static ProviderUserQuestion? ParseOpenCodeElicitation(string wireId, JsonElement body, string root,
        out bool unsupportedUploadForm)
    {
        if (OpenCodeAcpForms.Read(body, out unsupportedUploadForm) is not { } fields) return null;
        return new(wireId, Array.AsReadOnly(fields.Select(field => field.Question).ToArray()))
        {
            _elicitation = fields,
            _attachmentStore = new(root)
        };
    }

    private bool WriteOpenCodeElicitation(OpenCodeAcpForms.Field[] fields, IReadOnlyDictionary<string, IReadOnlyList<string>> answers)
    {
        using var data = new MemoryStream();
        using (var writer = new Utf8JsonWriter(data))
        {
            writer.WriteStartObject();
            writer.WriteString("action", "accept");
            writer.WriteStartObject("content");
            foreach (var field in fields)
            {
                var question = field.Question;
                if (!answers.TryGetValue(question.Id, out var values) || values.Count > 16 ||
                    values.Any(value => !IsWellFormedOpenCodeAnswer(value))) return false;
                var files = _attachments.Where(file => file.QuestionId == question.Id).ToArray();
                if (files.Length > 0 && (!field.CanAttach || files.Any(file => !SnapshotAvailable(file)))) return false;
                if (field.Numeric != OpenCodeAcpForms.NumericKind.None)
                {
                    if (values.Count > 1) return false;
                    var value = values.FirstOrDefault();
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        if (question.Required) return false;
                        continue;
                    }
                    if (!OpenCodeAcpForms.TryReadNumber(value, field.Numeric, out var number)) return false;
                    writer.WritePropertyName(question.Id);
                    writer.WriteRawValue(number);
                    continue;
                }
                if (values.Any(string.IsNullOrWhiteSpace)) return false;
                if (field.OtherFieldId is { } companion)
                {
                    // The visible single choice owns at most one answer. A
                    // known option keeps its native value; free text belongs
                    // only to the originally advertised companion property.
                    // Neither field grants attachment authority after folding.
                    if (values.Count > 1 || files.Length != 0) return false;
                    if (values.Count == 0) continue;
                    var answer = values[0];
                    if (field.Values.TryGetValue(answer, out var known))
                        writer.WriteString(question.Id, known);
                    else
                        writer.WriteString(companion, answer);
                    continue;
                }
                if (question.Multiple)
                {
                    // An unanswered optional field with a positive minimum is absent.
                    // An explicit empty selection under minItems:0 stays a JSON array.
                    if (values.Count == 0 && !question.Required && field.Minimum > 0) continue;
                    if (values.Count < field.Minimum || values.Count > field.Maximum ||
                        values.Distinct(StringComparer.Ordinal).Count() != values.Count ||
                        values.Any(value => !field.Values.ContainsKey(value))) return false;
                    writer.WriteStartArray(question.Id);
                    foreach (var value in values) writer.WriteStringValue(field.Values[value]);
                    writer.WriteEndArray();
                }
                else
                {
                    if (values.Count > 1) return false;
                    if (values.Count == 0 && files.Length == 0)
                    {
                        if (question.Required) return false;
                        // The ACP text schema permits a normalized empty answer.
                        if (question.AllowsOther && field.Values.Count == 0 && field.Minimum == 0)
                            writer.WriteString(question.Id, string.Empty);
                        continue;
                    }
                    var text = values.FirstOrDefault() ?? "";
                    if (!question.AllowsOther)
                    {
                        if (!field.Values.TryGetValue(text, out var known)) return false;
                        text = known;
                    }
                    if (field.Boolean)
                    {
                        if (text is not ("true" or "false")) return false;
                        writer.WriteBoolean(question.Id, text == "true");
                        continue;
                    }
                    if (files.Length > 0)
                    {
                        var references = string.Join('\n', files.Select(file => file.Reference));
                        text = text.Length == 0 ? references : text + "\n\n" + references;
                    }
                    if (text.Length < field.Minimum || text.Length > field.Maximum) return false;
                    writer.WriteString(question.Id, text);
                }
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        _reply = Encoding.UTF8.GetString(data.GetBuffer(), 0, checked((int)data.Length));
        _ready.TrySetResult();
        return true;
    }

    internal bool IsValidCustomAnswer(string questionId, string value)
    {
        var field = _elicitation?.FirstOrDefault(item => item.Question.Id == questionId);
        return field is null || field.Numeric == OpenCodeAcpForms.NumericKind.None ||
            IsWellFormedOpenCodeAnswer(value) && OpenCodeAcpForms.TryReadNumber(value, field.Numeric, out _);
    }

    internal bool IsValidSelectionCount(string questionId, int count)
    {
        var field = _elicitation?.FirstOrDefault(item => item.Question.Id == questionId && item.Question.Multiple);
        return field is null || count >= field.Minimum && count <= field.Maximum;
    }

    private static bool IsWellFormedOpenCodeAnswer(string? value) => value is not null &&
        value.Length <= MaximumAnswer && !value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'));

    public bool CanAttachTo(string questionId) => _attachmentStore is not null &&
        (_elicitation is null ? Questions.Any(question => question.Id == questionId) :
            _elicitation.Any(field => field.Question.Id == questionId && field.CanAttach));

    public bool MaySkip(ProviderUserQuestionItem question) => !question.Required &&
        (_elicitation is null ? question.Multiple :
            _elicitation.Any(field => field.Question.Id == question.Id));

    public bool SupportsAttachments => _attachmentStore is not null;

    public IReadOnlyList<ProviderQuestionAttachment> AttachmentsFor(string questionId)
    {
        lock (_sync) return _attachments.Where(file => file.QuestionId == questionId).Select(file => file.Display).ToArray();
    }

    // Move owned snapshots, not their bytes. Both lists count against the same
    // pending request limit so that undo never needs a new allocation or upload.
    public bool TrySetQuestionAttachmentsAside(string questionId, bool aside)
    {
        lock (_sync)
        {
            if (_retired || _ready.Task.IsCompleted || _imports != 0 || !CanAttachTo(questionId)) return false;
            var from = aside ? _attachments : _setAsideAttachments;
            var to = aside ? _setAsideAttachments : _attachments;
            if (to.Any(file => file.QuestionId == questionId)) return false;
            var selected = from.Where(file => file.QuestionId == questionId).ToArray();
            if (selected.Length == 0) return false;
            to.AddRange(selected);
            from.RemoveAll(file => file.QuestionId == questionId);
            return true;
        }
    }

    public async Task<ProviderQuestionAttachment?> ImportAttachmentAsync(string questionId, string name, Stream input, CancellationToken ct)
    {
        OpenCodeQuestionAttachments store;
        lock (_sync)
        {
            if (_attachmentStore is not { } current || _retired || _ready.Task.IsCompleted ||
                _attachments.Count + _setAsideAttachments.Count + _imports >= OpenCodeQuestionAttachments.MaximumFiles ||
                _setAsideAttachments.Any(file => file.QuestionId == questionId) ||
                !CanAttachTo(questionId))
                return null;
            store = current;
            _imports++;
        }
        OpenCodeQuestionAttachments.Snapshot? snapshot = null;
        try
        {
            snapshot = await store.ImportAsync(questionId, name, input, ct).ConfigureAwait(false);
            lock (_sync)
            {
                if (ct.IsCancellationRequested || _retired || _ready.Task.IsCompleted) return null;
                _attachments.Add(snapshot);
                var display = snapshot.Display;
                snapshot = null;
                return display;
            }
        }
        finally
        {
            if (snapshot is not null) store.Remove(snapshot.Path);
            lock (_sync) _imports--;
        }
    }

    public bool RemoveAttachment(string questionId, Guid id)
    {
        lock (_sync)
        {
            if (_retired || _ready.Task.IsCompleted || _attachments.FindIndex(file =>
                file.QuestionId == questionId && file.Display.Id == id) is not (>= 0 and var index)) return false;
            var file = _attachments[index];
            _attachments.RemoveAt(index);
            _attachmentStore!.Remove(file.Path);
            return true;
        }
    }

    // Mark immediately before the one allowed HTTP write; a timeout is ambiguous.
    internal bool TryBeginOpenCodeDelivery()
    {
        lock (_sync)
        {
            if (_retired) return false;
            _possiblyDelivered = true;
            return true;
        }
    }

    internal void DiscardUnacceptedOpenCodeAttachments()
    {
        lock (_sync)
        {
            _possiblyDelivered = false;
            ClearAttachmentSnapshots();
        }
    }

    internal void ClearOpenCodeAttachmentMetadata()
    {
        lock (_sync) _attachments.Clear();
    }

    public bool TryCancel()
    {
        lock (_sync)
        {
            if (!_ready.TrySetResult()) return false;
            ClearAttachmentSnapshots();
            return true;
        }
    }

    internal void Retire()
    {
        lock (_sync)
        {
            _retired = true;
            _reply = null;
            _ready.TrySetResult();
            if (!_possiblyDelivered) ClearAttachmentSnapshots();
        }
    }

    private void ClearSetAsideAttachments()
    {
        foreach (var file in _setAsideAttachments) _attachmentStore?.Remove(file.Path);
        _setAsideAttachments.Clear();
    }

    private void ClearAttachmentSnapshots()
    {
        ClearSetAsideAttachments();
        foreach (var file in _attachments) _attachmentStore?.Remove(file.Path);
        _attachments.Clear();
    }

    private static bool SnapshotAvailable(OpenCodeQuestionAttachments.Snapshot file)
    {
        try
        {
            var entry = new FileInfo(file.Path);
            return entry.Exists && entry.Length == file.Display.Size && entry.LinkTarget is null &&
                !entry.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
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
    internal static bool TryParseOpenCode(string wireId, JsonElement body, out ProviderUserQuestion? request, string? attachmentRoot = null)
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

        request = new(wireId, questions.AsReadOnly()) { OrderedAnswers = true,
            _attachmentStore = attachmentRoot is null ? null : new(attachmentRoot) };
        return true;
    }

    private static bool IsText(string? text, int max) => text is { Length: > 0 } &&
        text.Length <= max && !string.IsNullOrWhiteSpace(text);
}
