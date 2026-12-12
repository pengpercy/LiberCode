using System.Text.Json;
using LiberCode.Core.Orchestration;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

public enum CodexGoalAction { Show, Set, Pause, Resume, Clear }

/// <summary>Only an explicit composer send grants authority to change a native goal.</summary>
public sealed record CodexGoalCommand(CodexGoalAction Action, string? Objective = null)
{
    public static CodexGoalCommand? Parse(string prompt)
    {
        if (!ComposerSlashCommands.TryParseLeading(prompt, out var slash) ||
            !slash.Name.Equals("goal", StringComparison.OrdinalIgnoreCase)) return null;
        var argument = slash.Arguments.Trim();
        return argument.ToLowerInvariant() switch
        {
            "" => new(CodexGoalAction.Show),
            "pause" => new(CodexGoalAction.Pause),
            "resume" => new(CodexGoalAction.Resume),
            "clear" => new(CodexGoalAction.Clear),
            _ => new(CodexGoalAction.Set, argument)
        };
    }

    // Keep a new goal paused until this run owns a turn, so the server cannot
    // begin autonomous work before we have an interrupt target.
    internal async Task<(string? Reply, string? Prompt)> PrepareAsync(Func<string, string, Task<JsonElement>> rpc)
    {
        var current = (await rpc("thread/goal/get", "")).Field("goal");
        var objective = current.Text("objective");
        if (Action != CodexGoalAction.Set && string.IsNullOrWhiteSpace(objective))
            return ("当前会话没有目标。", null);
        switch (Action)
        {
            case CodexGoalAction.Show:
                return ($"目标（{current.Text("status")}）：{objective}", null);
            case CodexGoalAction.Clear:
                await rpc("thread/goal/clear", "");
                return ("已清除目标。", null);
            case CodexGoalAction.Pause:
                await rpc("thread/goal/set", ",\"status\":\"paused\"");
                return ("已暂停目标。", null);
            case CodexGoalAction.Set:
                await rpc("thread/goal/set", ",\"status\":\"paused\",\"objective\":" + Quote(Objective!));
                objective = Objective;
                break;
        }
        return (null, "This thread's goal is already set. Do not call create_goal. Work toward it now: " + objective);
    }
}
