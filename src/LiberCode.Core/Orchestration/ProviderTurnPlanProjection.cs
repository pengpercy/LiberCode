using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Maps only owned, explicit Codex plan frames to replaceable timeline artifacts.</summary>
public static class ProviderTurnPlanProjection
{
    public const int MaximumSteps = 128;
    public const int MaximumStepCharacters = 1_024;
    public const int MaximumChecklistCharacters = 48 * 1_024;
    public const int MaximumExplanationCharacters = 4_096;
    public const int MaximumProposalCharacters = 16_384;
    private const string ChecklistRow = "provider-plan:checklist";
    private const string ProposalRow = "provider-plan:proposal";

    public static bool TryParseCodex(string method, JsonElement parameters, string? expectedThreadId,
        string? expectedTurnId, [NotNullWhen(true)] out ProviderTurnPlan? plan)
    {
        plan = null;
        if (expectedThreadId is not { Length: > 0 and <= 256 } || expectedTurnId is not { Length: > 0 and <= 256 } ||
            string.IsNullOrWhiteSpace(expectedThreadId) || string.IsNullOrWhiteSpace(expectedTurnId) ||
            Text(parameters, "threadId", 256) != expectedThreadId || Text(parameters, "turnId", 256) != expectedTurnId)
            return false;

        // In Codex, turn/plan/updated is replace-all state from update_plan.
        if (method == "turn/plan/updated")
        {
            if (!parameters.TryGetProperty("plan", out var items) || items.ValueKind != JsonValueKind.Array ||
                items.GetArrayLength() > MaximumSteps)
                return false;
            string explanation = "";
            if (parameters.TryGetProperty("explanation", out var rawExplanation) &&
                rawExplanation.ValueKind != JsonValueKind.Null)
            {
                var parsedExplanation = Text(parameters, "explanation", MaximumExplanationCharacters);
                if (parsedExplanation is null) return false;
                explanation = parsedExplanation.Trim();
            }

            var steps = ImmutableArray.CreateBuilder<ProviderPlanStep>(items.GetArrayLength());
            var length = explanation.Length;
            foreach (var item in items.EnumerateArray())
            {
                var rawText = Text(item, "step", MaximumStepCharacters);
                var status = Text(item, "status", 12) switch
                {
                    "pending" => ProviderPlanStepStatus.Pending,
                    "inProgress" => ProviderPlanStepStatus.InProgress,
                    "completed" => ProviderPlanStepStatus.Completed,
                    _ => (ProviderPlanStepStatus?)null
                };
                var stepText = rawText?.Trim();
                if (string.IsNullOrWhiteSpace(stepText) || status is null ||
                    stepText.Length > MaximumChecklistCharacters - length)
                    return false;
                length += stepText.Length;
                steps.Add(new(stepText, status.Value));
            }
            plan = new(ProviderTurnPlanKind.TodoList, expectedTurnId, explanation, steps.MoveToImmutable(), "");
            return true;
        }

        // Deltas are not a confirmed proposal. Parse only the distinct, nonempty
        // plan item completion. Agent messages and commentary cannot become
        // actionable by containing headings or `<proposed_plan>` text.
        if (method != "item/completed" || !parameters.TryGetProperty("item", out var completion) ||
            Text(completion, "type", 12) != "plan" || Text(completion, "id", 256) is not { } id ||
            string.IsNullOrWhiteSpace(id) || Text(completion, "text", MaximumProposalCharacters) is not { } body ||
            string.IsNullOrWhiteSpace(body))
            return false;
        plan = new(ProviderTurnPlanKind.Proposal, id, "", [], body.Trim());
        return true;
    }

    private static string? Text(JsonElement element, string name, int maximumCharacters)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var field) ||
            field.ValueKind != JsonValueKind.String)
            return null;
        // Bound GetString allocation for escaped strings too. The pipe frame
        // may carry other large items not intended for this presentation.
        if (JsonMarshal.GetRawUtf8Value(field).Length > maximumCharacters * 6 + 2) return null;
        return field.GetString() is { } text && text.Length <= maximumCharacters ? text : null;
    }

    /// <summary>Applies a full checklist/proposal in the same slot; returns true when visible state changes.</summary>
    public static bool Apply(List<TurnActivityItem> rows, ProviderTurnPlan plan, string timestamp)
    {
        var id = plan.IsTodoList ? ChecklistRow : ProposalRow;
        var index = rows.FindIndex(row => row.Kind == ActivityKind.Plan && row.Id == id);
        if (index < 0)
        {
            if (!plan.HasSteps && !plan.HasProposal) return false;
            rows.Add(new(id, ActivityKind.Plan, plan.IsTodoList ? "任务清单" : "实施计划", "", timestamp, Plan: plan));
            return true;
        }

        var current = rows[index];
        if (current.Plan is { } previous &&
            previous.Kind == plan.Kind && previous.ItemId == plan.ItemId &&
            (plan.HasProposal || previous.Explanation == plan.Explanation && previous.Steps.SequenceEqual(plan.Steps)))
            return false; // A repeat of a completed proposal does not change its authoritative text.

        // Retain a cleared checklist slot so interleaved tool/response row
        // indices stay stable. The view suppresses snapshots with no steps.
        rows[index] = current with { Plan = plan };
        return true;
    }
}
