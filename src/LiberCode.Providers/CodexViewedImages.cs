using System.Runtime.InteropServices;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Providers;

// A provider path is an opaque equality witness, never a filename to resolve.
// The only transferable result is an ordinal in the original localImage input.
internal sealed class CodexViewedImages
{
    private readonly Dictionary<string, int> _accepted = new(StringComparer.Ordinal);

    internal ProviderStreamEvent? Observe(JsonElement frame, ProviderTurnRequest request,
        string threadId, string turnId, bool ownsTurn)
    {
        if (!ownsTurn || request.Selection.Driver != ProviderDriverKind.Codex || request.IsDelegated ||
            request.Launch?.Remote is not null || request.ManualCodexResume is not null ||
            string.IsNullOrWhiteSpace(request.ConversationOwnerId) || string.IsNullOrWhiteSpace(request.CodexThreadReuseScope) ||
            request.Attachments is not { Count: > 0 and <= 100 } sent || _accepted.Count >= sent.Count ||
            !ProviderSessionCheckpoint.IsNativeSessionId(threadId) || !ProviderSessionCheckpoint.IsNativeSessionId(turnId) ||
            frame.Field("id").ValueKind != JsonValueKind.Undefined || frame.Text("method") != "item/completed") return null;
        var body = frame.Field("params");
        var item = body.Field("item");
        if (body.Text("threadId") != threadId || body.Text("turnId") != turnId ||
            item.Text("type") != "imageView") return null;

        // The native imageView payload has only id, type and path; completion
        // belongs to the notification. Never reinterpret a failed/extended item.
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in item.EnumerateObject())
        {
            if (!keys.Add(field.Name)) return null;
            if (field.Name is "type" or "id" or "path") continue;
            if (field.Name == "status" && field.Value.ValueKind == JsonValueKind.String && field.Value.ValueEquals("completed")) continue;
            if (field.Name is "failure" or "error" && field.Value.ValueKind == JsonValueKind.Null) continue;
            return null;
        }
        var id = item.Field("id");
        var path = item.Field("path");
        if (id.ValueKind != JsonValueKind.String || JsonMarshal.GetRawUtf8Value(id).Length > 256 * 6 + 2 ||
            path.ValueKind != JsonValueKind.String ||
            JsonMarshal.GetRawUtf8Value(path).Length > TimelineToolOutput.MaximumPathCharacters * 6 + 2) return null;
        try
        {
            if (id.GetString() is not { Length: > 0 and <= 256 } key ||
                string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl) || _accepted.ContainsKey(key)) return null;
            for (var i = 0; i < sent.Count; i++)
            {
                var snapshot = sent[i];
                if (!snapshot.IsImage || snapshot.FilePath.Length > TimelineToolOutput.MaximumPathCharacters ||
                    !path.ValueEquals(snapshot.FilePath)) continue;
                if (_accepted.ContainsValue(i) || !Path.IsPathFullyQualified(snapshot.FilePath) ||
                    snapshot.FilePath.StartsWith("//", StringComparison.Ordinal) ||
                    snapshot.FilePath.StartsWith(@"\\", StringComparison.Ordinal)) return null;
                _accepted.Add(key, i);
                return new(ProviderStreamEventKind.ToolCallCompleted, "view_image", "view_image",
                    ActivityId: $"codex-viewed-image:{i}", Activity: ActivityKind.ReadOrSearch, NativeTurnId: turnId)
                    { ToolDisplayName = "查看图片", CodexViewedImageIndex = i };
            }
        }
        catch (InvalidOperationException) { } // Invalid escaped UTF-16 is not evidence.
        return null;
    }
}
