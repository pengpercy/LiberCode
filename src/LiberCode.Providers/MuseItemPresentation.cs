using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    internal static ProviderStreamEvent? PresentMuseItem(JsonElement item, string itemId)
    {
        var kind = Text(item, "kind");
        if (kind is not ("toolCall" or "userShell")) return null;

        var nativeStatus = Text(item, "status");
        if (nativeStatus == "inProgress") return null; // not a settled item
        var failed = nativeStatus is not ("completed" or "cancelled");
        var explanation = failed ? First(TextOrNull(item, "failureReason"), $"Muse reported {nativeStatus}.") : null;
        var output = First(TextOrNull(item, "visibleOutput"), TextOrNull(Field(item, "result"), "summary"),
            TextOrNull(item, "text"), MuseSummary(item), TextOrNull(item, "finalSummary"), TextOrNull(item, "fallbackText"), TextOrNull(item, "objective"));
        var detail = explanation is null ? output : string.IsNullOrEmpty(output) ? explanation : explanation + "\n" + output;
        var tool = First(TextOrNull(item, "tool"), kind)!;
        JsonElement args = default;
        if (TextOrNull(item, "args") is { Length: > 0 and <= 262_144 } raw)
            args = Json(raw); // Partial model-authored arguments are not structured file data.

        if (kind == "userShell" || ContainsAny(tool, "shell", "bash", "exec_command"))
        {
            var command = First(TextOrNull(item, "commandText"), Arg(args, "command", "cmd"), TextOrNull(item, "args"), tool);
            return new(ProviderStreamEventKind.ToolCallCompleted, command!, tool, detail, ActivityId: itemId,
                Activity: ActivityKind.Command, ToolFailed: failed);
        }
        if (ContainsAny(tool, "write", "edit", "patch") &&
            Arg(args, "file_path", "path", "filePath")?.Trim() is { Length: > 0 } file)
        {
            var change = new ProviderNativeFileChange(file,
                Arg(args, "old_string", "old_str", "oldStr", "oldText"),
                Arg(args, "new_string", "new_str", "newStr", "newText", "content"),
                Arg(args, "diff", "patch", "diffStr"));
            return new(ProviderStreamEventKind.ToolCallCompleted, file, tool, detail ?? change.Patch, ActivityId: itemId,
                Activity: ActivityKind.FileEdit, ToolFailed: failed, ChangedFiles: [file],
                NativeFileChange: nativeStatus == "completed" ? change : null);
        }

        return new(ProviderStreamEventKind.ToolCallCompleted, explanation is null ? tool : tool + ": " + explanation,
            tool, detail, ActivityId: itemId, Activity: ActivityKind.Tool, ToolFailed: failed);
    }

    private static string? MuseSummary(JsonElement item)
    {
        if (Field(item, "summary") is not { ValueKind: JsonValueKind.Array } summary) return null;
        var lines = new List<string>();
        foreach (var line in summary.EnumerateArray())
        {
            if (line.ValueKind != JsonValueKind.String) return null;
            lines.Add(line.GetString()!);
        }
        return string.Join('\n', lines);
    }

    private static bool ContainsAny(string value, params string[] needles) =>
        needles.Any(needle => value.Contains(needle, StringComparison.OrdinalIgnoreCase));

    private static string? Arg(JsonElement args, params string[] keys) =>
        First(keys.Select(key => TextOrNull(args, key)).ToArray());

    private static string? TextOrNull(JsonElement parent, string key) =>
        Field(parent, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static string? First(params string?[] values) => values.FirstOrDefault(value => value is not null);
}
