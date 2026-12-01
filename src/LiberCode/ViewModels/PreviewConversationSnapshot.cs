using System.Text.Json;
using System.Text.Json.Serialization;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

internal sealed record PreviewConversationSnapshot(
    int Version, string MainThreadId, IReadOnlyList<ThreadRecord> Threads, IReadOnlyList<DelegatedTaskRecord> Agents)
{
    internal static PreviewConversationSnapshot? LoadLocal()
    {
        // A real transcript is private preview data and must stay outside the app bundle and live SQLite database.
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".libercode", "preview", "t3-thread.json");
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            var snapshot = JsonSerializer.Deserialize(stream, PreviewConversationJson.Default.PreviewConversationSnapshot);
            return snapshot is { Version: 1 } && snapshot.Threads.Any(thread => thread.ThreadId == snapshot.MainThreadId)
                ? snapshot : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Trace.TraceWarning("LiberCode preview snapshot could not be loaded: {0}", ex.Message);
            return null;
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PreviewConversationSnapshot))]
internal sealed partial class PreviewConversationJson : JsonSerializerContext;
