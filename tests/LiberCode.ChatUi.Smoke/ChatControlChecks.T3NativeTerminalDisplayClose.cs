using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeTerminalDisplayClose()
    {
        // These display-only tabs have no directory, transport, launch plan,
        // cancellation callback, or process; closing just releases local UI state.
        using var primary = new TerminalTab("fixture-common-id", "Primary", "");
        using var secondary = new TerminalTab("fixture-split", "Secondary", "");
        using var peer = new TerminalTab("fixture-common-id", "Peer", "");
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var otherWorkspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        workspace.Terminals.Add(primary);
        workspace.Terminals.Add(secondary);
        workspace.ActiveTerminal = primary;
        workspace.SecondaryTerminal = secondary;
        workspace.IsTerminalSplitVertical = true;
        workspace.IsTerminalOpen = true;
        otherWorkspace.Terminals.Add(peer);
        otherWorkspace.ActiveTerminal = peer;
        otherWorkspace.IsTerminalOpen = true;

        workspace.CloseTerminalCommand.Execute(null);
        Require(ReferenceEquals(workspace.ActiveTerminal, primary) &&
            workspace.Terminals.SequenceEqual([primary]) && workspace.SecondaryTerminal is null &&
            workspace.IsTerminalSinglePane && !workspace.IsTerminalSplitVerticalView && workspace.IsTerminalOpen,
            "closing the inert secondary pane leaves one valid active surface");
        workspace.CloseTerminalCommand.Execute(null);
        Require(workspace.ActiveTerminal is null && workspace.Terminals.Count == 0 && !workspace.IsTerminalOpen &&
            !workspace.IsTerminalSplitHorizontalView && !workspace.IsTerminalSplitVerticalView,
            "closing the last inert surface clears its native display state");
        Require(otherWorkspace.IsTerminalOpen && otherWorkspace.Terminals.SequenceEqual([peer]) &&
            ReferenceEquals(otherWorkspace.ActiveTerminal, peer),
            "an independent in-memory workspace with a same-named terminal is not affected");
    }
}
