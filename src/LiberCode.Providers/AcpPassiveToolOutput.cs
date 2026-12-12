using System.Runtime.InteropServices;
using System.Text.Json;
using LiberCode.Core.Orchestration;

namespace LiberCode.Providers;

/// <summary>Projects explicit command output content into the existing timeline output slot.</summary>
internal static class AcpPassiveToolOutput
{
    internal const int MaximumTailCharacters = 8_000;
    private const int MaximumInputBytes = 1_048_576;
    private const int MaximumBlocks = 128;

    internal static string? ReadTerminalCommandTail(JsonElement update) => ReadCommandTail(update, out _);

    internal static string? ReadCommandTail(JsonElement update, out int characters)
    {
        characters = 0;
        var content = update.Field("content");
        if (content.ValueKind != JsonValueKind.Array || content.GetArrayLength() > MaximumBlocks ||
            JsonMarshal.GetRawUtf8Value(content).Length > MaximumInputBytes) return null;

        string? result = null;
        foreach (var wrapper in content.EnumerateArray())
        {
            if (wrapper.Text("type") != "content") continue;
            var block = wrapper.Field("content");
            if (block.Text("type") != "text" || block.Text("text") is not { Length: > 0 } text) continue;
            characters += text.Length;
            // Keep only the bounded tail; don't hold prior, superseded chunks,
            // rawInput/rawOutput objects, or decoded/linked non-text resources.
            result = TimelineToolOutput.RetainTail(result is null ? text : string.Concat(result, "\n", text),
                maxCharacters: MaximumTailCharacters);
        }

        return result;
    }
}
