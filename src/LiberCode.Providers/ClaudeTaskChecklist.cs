using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Providers;

/// <summary>Projects correlated, successful root task-tool results to the current turn's display-only checklist.</summary>
internal sealed class ClaudeTaskChecklist(Func<IEnumerable<(string Id, ProviderPlanStep Step)>>? restore = null)
{
    private const int MaximumToolCalls = ProviderTurnPlanProjection.MaximumSteps * 2;
    private readonly string _planId = "claude-tasks-" + Guid.NewGuid().ToString("N");
    private readonly HashSet<string> _seenToolCalls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskToolCall> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProviderPlanStep> _steps = new(StringComparer.Ordinal);
    private int _characters;
    private bool _attemptedRestore;

    public ProviderTurnPlan? Observe(JsonElement frame)
    {
        if (frame.Field("parent_tool_use_id").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ||
            frame.Field("message").Field("content") is not { ValueKind: JsonValueKind.Array } content)
            return null;

        if (frame.Text("type") == "assistant")
        {
            foreach (var item in content.EnumerateArray())
            {
                if (_seenToolCalls.Count == MaximumToolCalls) break;
                if (item.Text("type") != "tool_use" || ReadText(item, "id", 256) is not { } id ||
                    item.Text("name") is not ("TaskCreate" or "TaskUpdate") || !_seenToolCalls.Add(id))
                    continue;

                if (item.Text("name") == "TaskCreate")
                {
                    _pending.Add(id, new(true, null, null, null));
                    continue;
                }
                var input = item.Field("input");
                if (ReadText(input, "taskId", 64) is not { } taskId) continue;
                var subject = ReadText(input, "subject", ProviderTurnPlanProjection.MaximumStepCharacters);
                var status = input.Text("status") switch
                {
                    "pending" => ProviderPlanStepStatus.Pending,
                    "in_progress" => ProviderPlanStepStatus.InProgress,
                    "completed" => ProviderPlanStepStatus.Completed,
                    _ => (ProviderPlanStepStatus?)null
                };
                if (subject is null && status is null ||
                    input.Field("subject").ValueKind != JsonValueKind.Undefined && subject is null ||
                    input.Field("status").ValueKind != JsonValueKind.Undefined && status is null)
                    continue;
                _pending.Add(id, new(false, taskId, subject, status));
            }
            return null;
        }

        // Claude attaches one top-level tool_use_result, not one per content
        // block. Do not guess which result it describes in a multi-result frame.
        if (frame.Text("type") != "user" || content.GetArrayLength() != 1) return null;
        var result = content[0];
        if (result.Text("type") != "tool_result" || ReadText(result, "tool_use_id", 256) is not { } toolId ||
            !_pending.Remove(toolId, out var call) ||
            result.Field("is_error").ValueKind is not (JsonValueKind.False or JsonValueKind.Undefined) ||
            frame.Field("tool_result_meta").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            return null;

        var output = frame.Field("tool_use_result");
        if (call.Create)
        {
            var task = output.Field("task");
            if (ReadText(task, "id", 64) is not { } taskId ||
                ReadText(task, "subject", ProviderTurnPlanProjection.MaximumStepCharacters) is not { } subject)
                return null;
            var restored = Restore();
            if (_steps.ContainsKey(taskId) || _steps.Count >= ProviderTurnPlanProjection.MaximumSteps ||
                subject.Length > ProviderTurnPlanProjection.MaximumChecklistCharacters - _characters)
                return restored ? Snapshot() : null;
            _steps.Add(taskId, new(subject, ProviderPlanStepStatus.Pending));
            _characters += subject.Length;
        }
        else
        {
            if (output.Field("success").ValueKind != JsonValueKind.True || call.TaskId is not { } taskId ||
                ReadText(output, "taskId", 64) != taskId)
                return null;
            var restored = Restore();
            if (!_steps.TryGetValue(taskId, out var previous))
                return restored ? Snapshot() : null;
            var updated = previous with { Text = call.Subject ?? previous.Text, Status = call.Status ?? previous.Status };
            var nextSize = _characters - previous.Text.Length + updated.Text.Length;
            if (updated == previous || nextSize > ProviderTurnPlanProjection.MaximumChecklistCharacters)
                return restored ? Snapshot() : null;
            _steps[taskId] = updated;
            _characters = nextSize;
        }
        return Snapshot();
    }

    private ProviderTurnPlan Snapshot() =>
        new(ProviderTurnPlanKind.TodoList, _planId, "", _steps.Values.ToImmutableArray(), "");

    private bool Restore()
    {
        if (_attemptedRestore) return false;
        _attemptedRestore = true;
        if (restore is null) return false;
        foreach (var (id, step) in restore())
            if (_steps.TryAdd(id, step)) _characters += step.Text.Length;
        return _steps.Count != 0;
    }

    private static string? ReadText(JsonElement container, string name, int maximum)
    {
        var field = container.Field(name);
        if (field.ValueKind != JsonValueKind.String || JsonMarshal.GetRawUtf8Value(field).Length > maximum * 6 + 2 ||
            field.GetString() is not { Length: > 0 } text || text.Length > maximum || text.Any(char.IsControl))
            return null;
        var trimmed = text.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private sealed record TaskToolCall(bool Create, string? TaskId, string? Subject, ProviderPlanStepStatus? Status);
}
