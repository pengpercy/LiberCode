using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Orchestration;

public static partial class TimelineToolOutput
{
    private const int FailureScanLength = 32 * 1024;
    private const int MaximumMetadataBytes = 16 * 1024;
    private const int MaximumResultDepth = 4;
    private const int MaximumResultNodes = 128;
    private const int MaximumResultBlocks = 32;
    private const int MaximumIdLength = 256;

    public readonly record struct ThreadResultMetadata(string? ThreadId, string? MessageId, bool Failed)
    {
        // The existing tool-output control displays this as inert text. Never copy
        // provider prose, an error message, or a destination from the result.
        public string? Preview => (ThreadId, MessageId) switch
        {
            ({ } thread, { } message) => $"threadId: {thread}\nmessageId: {message}",
            ({ } thread, null) => $"threadId: {thread}",
            (null, { } message) => $"messageId: {message}",
            _ => null
        };
    }

    public static bool CommandIndicatesFailure(int? exitCode, string? output)
    {
        if (exitCode is { } reported) return reported != 0;
        if (string.IsNullOrEmpty(output)) return false;
        return ToolOutputIndicatesFailure(output.AsSpan(0, Math.Min(output.Length, FailureScanLength))) ||
            output.Length > FailureScanLength && ToolOutputIndicatesFailure(output.AsSpan(output.Length - FailureScanLength));
    }

    public static bool ToolOutputIndicatesFailure(ReadOnlySpan<char> output) =>
        DefiniteFailure().IsMatch(output) ||
        output.Contains("cannot find path", StringComparison.OrdinalIgnoreCase) &&
        output.Contains("because it does not exist", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("is not recognized", StringComparison.OrdinalIgnoreCase) &&
        output.Contains("the term '", StringComparison.OrdinalIgnoreCase);

    /// <summary>Pure bounded projection of the already received MCP envelope. No tool is invoked.</summary>
    public static ThreadResultMetadata CompactThreadResult(JsonElement value)
    {
        var budget = new ResultBudget();
        var metadata = ReadResult(value, budget, 0);
        return budget.Exceeded ? new(null, null, metadata.Failed) : metadata;
    }

    private sealed class ResultBudget
    {
        public int RemainingBytes = MaximumMetadataBytes;
        public int RemainingNodes = MaximumResultNodes;
        public bool Exceeded;
    }

    private static ThreadResultMetadata ReadResult(JsonElement value, ResultBudget budget, int depth)
    {
        if (depth > MaximumResultDepth || budget.RemainingNodes-- <= 0)
        {
            budget.Exceeded = true;
            return default;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString() ?? "";
            var bytes = text.Length <= budget.RemainingBytes ? Encoding.UTF8.GetByteCount(text) : int.MaxValue;
            if (bytes > budget.RemainingBytes)
            {
                budget.Exceeded = true;
                return default;
            }
            budget.RemainingBytes -= bytes;
            try
            {
                using var envelope = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
                return ReadResult(envelope.RootElement, budget, depth + 1);
            }
            catch (JsonException) { return default; }
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            if (value.GetArrayLength() > MaximumResultBlocks)
            {
                budget.Exceeded = true;
                return default;
            }
            var foundIds = false;
            ThreadResultMetadata combined = default;
            foreach (var block in value.EnumerateArray())
            {
                var kind = Field(block, "type");
                // Explicitly typed resources, media and app references are
                // never text results. Older trusted adapters omitted "type".
                if (kind.ValueKind != JsonValueKind.Undefined &&
                    (kind.ValueKind != JsonValueKind.String || !kind.ValueEquals("text"))) continue;
                var text = Field(block, "text");
                if (Field(text, "text") is { ValueKind: not JsonValueKind.Undefined } nested) text = nested;
                var current = ReadResult(text, budget, depth + 1);
                if (!foundIds && (current.ThreadId is not null || current.MessageId is not null))
                {
                    foundIds = true;
                    combined = combined with { ThreadId = current.ThreadId, MessageId = current.MessageId };
                }
                if (current.Failed) combined = combined with { Failed = true };
                if (budget.Exceeded) break;
            }
            return combined;
        }

        if (value.ValueKind != JsonValueKind.Object) return default;
        var failed = Field(value, "isError").ValueKind == JsonValueKind.True ||
            Field(value, "is_error").ValueKind == JsonValueKind.True ||
            Field(value, "_tag") is { ValueKind: JsonValueKind.String } tag && tag.ValueEquals("OrchestratorMcpFailure") ||
            Field(value, "error").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);

        var content = Field(value, "structuredContent");
        if (content.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) content = Field(value, "content");
        if (content.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            var nested = ReadResult(content, budget, depth + 1);
            return nested with { Failed = failed || nested.Failed };
        }

        return new(ReadId(value, "threadId"), ReadId(value, "messageId"), failed);
    }

    private static JsonElement Field(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var property) ? property : default;

    private static string? ReadId(JsonElement value, string key)
    {
        var property = Field(value, key);
        var id = property.ValueKind == JsonValueKind.String ? property.GetString() : null;
        return id is { Length: > 0 and <= MaximumIdLength } &&
            id.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-' or ':') ? id : null;
    }

    [GeneratedRegex(
        @"file not found|no files found|enoent|no such file|commandnotfoundexception|command not found|is not recognized as the name of a cmdlet|a parameter cannot be found that matches parameter name|exit(?:ed)? with exit code\s+[1-9][0-9]*|exit code\s*[:\s]\s*[1-9][0-9]*\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex DefiniteFailure();
}
