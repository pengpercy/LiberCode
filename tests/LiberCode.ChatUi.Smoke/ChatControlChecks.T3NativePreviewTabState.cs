using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native singleton inspector surfaces only; there is no browser server/session list.
    internal static void T3NativePreviewTabState()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        Open("Preview");
        const string firstAddress = "http://localhost:5281/fixture";
        workspace.PreviewAddress = firstAddress;
        workspace.RefreshPreviewCommand.Execute(null);
        Require(workspace.DisplayedPreviewAddress == firstAddress, "preview address is validated locally, without a live read");

        Open("Files");
        var closed = Tab("Preview");
        Require(Tab("Files").IsSelected && !closed.IsSelected, "multiple inspector surfaces remain while selection changes");
        workspace.CloseInspectorTabCommand.Execute(closed);
        Require(!workspace.InspectorTabs.Any(row => row.Id == "Preview") && Tab("Files").IsSelected,
            "closing a background preview removes it immediately without stealing Files focus");

        var changes = 0;
        workspace.InspectorTabs.CollectionChanged += (_, _) => changes++;
        var active = Tab("Files");
        workspace.CloseInspectorTabCommand.Execute(closed);
        workspace.MoveInspectorTab(closed, active, after: false);
        workspace.MoveInspectorTab(active, closed, after: true);
        Open("Files");
        Require(changes == 0 && ReferenceEquals(Tab("Files"), active) &&
            !workspace.InspectorTabs.Any(row => row.Id == "Preview"),
            "retired tab inputs and duplicate selection do not publish or resurrect a tab");

        Open("Preview");
        workspace.PreviewAddress = "http://";
        workspace.RefreshPreviewCommand.Execute(null);
        var staleRestore = workspace.PreviewAddressRecovery;
        Require(staleRestore is not null, "a rejected local address exposes one scoped restore action");
        const string newerAddress = "http://localhost:5282/newer";
        workspace.PreviewAddress = newerAddress;
        workspace.RefreshPreviewCommand.Execute(null);
        workspace.RestorePreviewAddressCommand.Execute(staleRestore);
        Require(workspace.DisplayedPreviewAddress == newerAddress && workspace.PreviewAddress == newerAddress,
            "an outdated address action cannot replace a newer accepted address in the same local surface");
        workspace.CloseInspectorTabCommand.Execute(Tab("Preview"));
        Require(!workspace.InspectorTabs.Any(row => row.Id == "Preview") && Tab("Files").IsSelected,
            "closing the selected preview returns focus to the surviving local tab");

        void Open(string id) => workspace.SelectInspectorTabCommand.Execute(id);
        InspectorTab Tab(string id) => workspace.InspectorTabs.Single(row => row.Id == id);
    }
}
