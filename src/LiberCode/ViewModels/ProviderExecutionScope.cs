using LiberCode.Contracts;
using LiberCode.Core.Lifecycle;
using LiberCode.Helpers;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Does not include preparation, a terminal provider's teardown, or local settlement.
    private readonly Dictionary<string, ProviderExecutionScope> _activeProviderExecutions = [];
    private readonly Dictionary<string, ModelSelection> _preparingProviderExecutions = [];

    private void RetireOwnedProviderInstanceRuns(ProviderInstanceInfo retired)
    {
        // Mark rented Codex connections before cancellation can put one back
        // into an idle slot. The exact settings removal is already durable.
        if (_providerRouter.Resolve(retired.Driver) is CodexCliDriver codex)
            _ = RetireParkedCodexInstanceAsync(codex, retired.InstanceId);

        foreach (var (threadId, run) in _liveRuns.ToArray())
        {
            var selection = _activeProviderExecutions.GetValueOrDefault(threadId)?.Selection ??
                _preparingProviderExecutions.GetValueOrDefault(threadId);
            if (selection is null || selection.InstanceId != retired.InstanceId ||
                selection.Driver != retired.Driver || !OwnsProviderRun(threadId, run))
                continue;

            // Retirement is not a user Stop-and-resend request. Leave the
            // existing queue and draft untouched while this owned run settles.
            ConsumeQueueResumeAfterStop(threadId, run);
            _restartAfterSteer.Remove(threadId);
            var failures = BackgroundCancellation.Request(run);
            if (failures != 0)
                AppDiagnostics.Event("conversation.provider.retire-cancel-callback-faults", value: failures);
        }
    }

    private static async Task RetireParkedCodexInstanceAsync(CodexCliDriver driver, string instanceId)
    {
        var failures = await driver.RetireParkedProviderInstanceAsync(instanceId).ConfigureAwait(false);
        if (failures != 0)
            AppDiagnostics.Event("conversation.provider.retire-parked-close-faults", value: failures);
    }

    private sealed record ProviderExecutionScope(
        ModelSelection Selection, RuntimeMode RuntimeMode, InteractionMode InteractionMode,
        bool IsLocal, bool IsDirectComposerTurn, string? RemoteHost)
    {
        public string? NativeSessionScope { get; init; }
        public bool OpenCodeReplyObserved { get; init; }
    }

    internal HashSet<string> ActiveHostPressureTargets() => _activeProviderExecutions.Values
        .Select(execution => execution.RemoteHost).OfType<string>().ToHashSet(StringComparer.Ordinal);
}
