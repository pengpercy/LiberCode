using System.Reflection;
using Avalonia.Threading;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeSnoozeSweep()
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var seed = new InMemoryOrchestrationEngine();
        var template = seed.CreateThread("snooze-sweep-fixture", "Fixture", "Synthetic", Selection);
        var expired = Enumerable.Range(0, 40).Select(i => template with { ThreadId = $"elapsed-{i}" }).ToArray();
        var future = template with { ThreadId = "future" };
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine([.. expired, future]), staticPreview: true);
        var type = typeof(MainWindowViewModel);
        var deadlines = (Dictionary<string, DateTimeOffset>)type.GetField("_snoozes", members)!.GetValue(workspace)!;
        var sweep = type.GetMethod("ExpireThreadSnoozes", members)!;
        var timer = type.GetField("_threadSnoozeTimer", members)!;
        var baseline = DateTimeOffset.UtcNow;
        var futureDeadline = baseline.AddDays(1);
        for (var i = 0; i < expired.Length; i++)
            deadlines.Add(expired[i].ThreadId, baseline.AddMinutes(-i - 1));
        deadlines.Add(future.ThreadId, futureDeadline);
        try
        {
            Require(workspace.IsStaticPreview && deadlines.Count == 41,
                "all deadlines are fixture-only and no persistent store can run");
            sweep.Invoke(workspace, []);
            Require(deadlines.Count == 1 && deadlines.GetValueOrDefault(future.ThreadId) == futureDeadline &&
                workspace.IsSnoozed(future) && expired.All(thread => !workspace.IsSnoozed(thread)),
                "one native catch-up invocation clears every elapsed deadline and preserves the next future wake");
            sweep.Invoke(workspace, []);
            Require(deadlines.Count == 1 && deadlines.GetValueOrDefault(future.ThreadId) == futureDeadline,
                "replaying the same sweep cannot clear a future deadline");
        }
        finally { ((DispatcherTimer?)timer.GetValue(workspace))?.Stop(); }
    }
}
