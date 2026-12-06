using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Does not include preparation, a terminal provider's teardown, or local settlement.
    private readonly Dictionary<string, ProviderExecutionScope> _activeProviderExecutions = [];
    private readonly Dictionary<string, ModelSelection> _preparingProviderExecutions = [];

    private sealed record ProviderExecutionScope(
        ModelSelection Selection, RuntimeMode RuntimeMode, InteractionMode InteractionMode,
        bool IsLocal, bool IsDirectComposerTurn, string? RemoteHost);

    internal HashSet<string> ActiveHostPressureTargets() => _activeProviderExecutions.Values
        .Select(execution => execution.RemoteHost).OfType<string>().ToHashSet(StringComparer.Ordinal);
}
