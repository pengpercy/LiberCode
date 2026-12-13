using System.Text.Json;
using LiberCode.Contracts;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

// Transient display evidence only. Do not put provider text or native IDs in
// the serialized work log, activity titles, or a record's debug string.
public sealed class CodexWatchReply
{
    private readonly string _earlier;
    private readonly string _final;
    public string WatchId { get; }

    internal CodexWatchReply(string earlier, string watchId, string final) =>
        (_earlier, WatchId, _final) = (earlier, watchId, final);

    public bool Matches(string earlier, string final) => earlier == _earlier && final == _final;
}

// One ordered suffix in one native turn: a typed answer, one exact successful
// T3 watch, then a typed final answer. Never classify prose or display labels.
internal sealed class CodexWatchReplyTracker
{
    private string? _answerId, _answer, _watchId, _signoffId;
    private bool _watched;
    private CodexWatchReply? _pair;

    internal ProviderStreamEvent Complete(CodexTurnUsage? usage) =>
        new(ProviderStreamEventKind.Completed, "", CodexUsage: usage) { CodexWatchReply = _pair };

    internal void Observe(string method, JsonElement body, string threadId, string turnId)
    {
        if (_answer is null && method != "item/completed") return;
        try
        {
            if (body.Text("threadId") == threadId && body.Text("turnId") == turnId &&
                Advance(method, body)) return;
        }
        catch (InvalidOperationException) { } // malformed UTF-16 in optional metadata
        _answerId = _answer = _watchId = _signoffId = null;
        _watched = false;
        _pair = null;
    }

    private bool Advance(string method, JsonElement body)
    {
        if (_watched && _pair is null && method == "item/agentMessage/delta")
            return Signoff(body.Text("itemId"));
        if (method is not ("item/started" or "item/completed")) return false;
        var item = body.Field("item");
        if (item.Text("id") is not { Length: > 0 and <= 512 } id ||
            string.IsNullOrWhiteSpace(id) || id.Any(char.IsControl)) return false;
        if (item.Text("type") == "agentMessage")
        {
            if (method == "item/started") return _watched && _pair is null && Signoff(id);
            if (item.Text("phase") is not ("partial_answer" or "final_answer") || item.Text("delivery") == "async" ||
                item.Text("text")?.Trim() is not { Length: > 0 and <= 2_000_000 } text) return false;
            if (_watched && _pair is null && item.Text("phase") == "final_answer" && Signoff(id))
            {
                _pair = new(_answer!, _watchId!, text);
                return true;
            }
            _answerId = id;
            _answer = text;
            _watchId = _signoffId = null;
            _watched = false;
            _pair = null;
            return true;
        }
        if (_answer is null || _watched || item.Text("type") != "mcpToolCall" ||
            item.Text("server") != "t3-code" || item.Text("tool") != "watch_pull_request" ||
            id == _answerId || item.Field("error").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            return false;
        if (method == "item/started" && _watchId is null && item.Text("status") == "inProgress")
        {
            _watchId = id;
            return true;
        }
        var result = item.Field("result");
        _watched = method == "item/completed" && id == _watchId && item.Text("status") == "completed" &&
            result.Field("content").ValueKind == JsonValueKind.Array &&
            result.Field("isError").ValueKind is JsonValueKind.Undefined or JsonValueKind.False;
        return _watched;
    }

    private bool Signoff(string? id) => id is { Length: > 0 and <= 512 } && id != _answerId &&
        id != _watchId && (_signoffId ??= id) == id;
}
