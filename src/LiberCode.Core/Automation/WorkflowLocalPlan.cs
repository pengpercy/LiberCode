namespace LiberCode.Core.Automation;

/// <summary>A deliberately small local DSL. No shell, file paths, imports or executable substitutions.</summary>
public sealed class WorkflowLocalPlan
{
    public const int MaximumTextLength = 16_384;
    public const int MaximumDelayMilliseconds = 30_000;
    private sealed record Operation(string Id, WorkflowStepKind Kind, int Delay, string? OperatingSystem, IReadOnlyList<string> Dependencies);
    private readonly IReadOnlyList<Operation> _operations;
    private WorkflowLocalPlan(IReadOnlyList<Operation> operations)
    {
        _operations = operations;
        Definitions = Array.AsReadOnly(operations.Select(op => new WorkflowStepDefinition(op.Id, op.Kind, op.Dependencies)).ToArray());
        Preview = WorkflowDryRun.Validate(Definitions);
    }

    public IReadOnlyList<WorkflowStepDefinition> Definitions { get; }
    public WorkflowDryRunResult Preview { get; }

    public IReadOnlyList<string> DescribeExecution() => Preview.Steps.Select(step =>
    {
        var op = _operations.First(operation => operation.Id == step.Id);
        var action = op.Kind == WorkflowStepKind.Sleep ? $"delay {op.Delay} ms" : $"platform {op.OperatingSystem}";
        return $"{op.Id} | {action}" + (step.DependsOn.Count > 0 ? $" ← {string.Join(", ", step.DependsOn)}" : "");
    }).ToArray();

    public static bool TryParse(string? text, out WorkflowLocalPlan? plan, out string? error)
    {
        plan = null;
        error = null;
        if (text is null || text.Length > MaximumTextLength)
        {
            error = "Workflow text is missing or too long.";
            return false;
        }

        var operations = new List<Operation>();
        var lineNumber = 0;
        foreach (var line in text.Split('\n'))
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (operations.Count == WorkflowDryRun.MaximumSteps)
            {
                error = "Too many workflow steps.";
                return false;
            }
            var fields = line.Split('|', StringSplitOptions.TrimEntries);
            if (fields.Length is not (3 or 4))
            {
                error = $"Line {lineNumber}: expected ID | action | value | optional dependencies.";
                return false;
            }
            var deps = fields.Length == 4 && fields[3].Length > 0
                ? Array.AsReadOnly(fields[3].Split(',', StringSplitOptions.TrimEntries)) : Array.AsReadOnly(Array.Empty<string>());
            if (fields[1] == "delay" && int.TryParse(fields[2], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var delay) && delay is >= 0 and <= MaximumDelayMilliseconds)
                operations.Add(new(fields[0], WorkflowStepKind.Sleep, delay, null, deps));
            else if (fields[1] == "platform" && fields[2] is "linux" or "macos" or "windows")
                operations.Add(new(fields[0], WorkflowStepKind.Step, 0, fields[2], deps));
            else
            {
                error = $"Line {lineNumber}: use delay (0–30000 ms) or platform (linux, macos, windows).";
                return false;
            }
        }

        plan = new(operations.AsReadOnly());
        if (plan.Preview.IsValid) return true;
        error = string.Join(Environment.NewLine, plan.Preview.Problems.Take(6).Select(problem => problem.Message));
        plan = null;
        return false;
    }

    public async Task<WorkflowManualRunResult> RunAsync(Guid runId, Action<WorkflowStepObservation>? observe,
        CancellationToken token)
    {
        var operations = _operations.ToDictionary(op => op.Id, StringComparer.Ordinal);
        var runner = new WorkflowManualRunner(operations.ToDictionary(p => p.Key, p => p.Value.Kind, StringComparer.Ordinal),
            async (step, cancellation) =>
            {
                var op = operations[step.Id];
                if (op.Kind == WorkflowStepKind.Sleep)
                {
                    await Task.Delay(op.Delay, cancellation).ConfigureAwait(false);
                    return WorkflowLocalStepResult.Succeeded;
                }
                bool matched = op.OperatingSystem switch
                {
                    "linux" => OperatingSystem.IsLinux(),
                    "macos" => OperatingSystem.IsMacOS(),
                    "windows" => OperatingSystem.IsWindows(),
                    _ => false
                };
                return matched ? WorkflowLocalStepResult.Succeeded : WorkflowLocalStepResult.Failed;
            }, TimeSpan.FromSeconds(35));
        return await runner.RunAsync(Definitions, runId, observe, token).ConfigureAwait(false);
    }
}
