using System.Text.Json;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    // Presentation only: do not access or retain tool content, command text or paths.
    internal static bool PiToolFailed(JsonElement frame)
    {
        if (Text(frame, "type") != "tool_execution_end") return false;
        if (Field(frame, "isError").ValueKind == JsonValueKind.True) return true;
        if (Text(frame, "toolName") is not ("bash" or "powershell")) return false;

        var result = Field(frame, "result");
        var exit = Field(Field(result, "structuredContent"), "exit_code");
        if (exit.ValueKind == JsonValueKind.Number && exit.TryGetInt32(out var exitCode))
            return exitCode != 0;

        exit = Field(Field(result, "details"), "exitCode");
        return exit.ValueKind == JsonValueKind.Number && exit.TryGetInt32(out exitCode) && exitCode != 0;
    }
}
