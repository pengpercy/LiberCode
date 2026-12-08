using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 rightPanelStore.test.ts:723, :734, :762, :827 (native singleton tab analogues).
    internal static void T3NativeInspectorTabLifecycle()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var independentWindow = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var initialOther = independentWindow.InspectorTabs.Select(tab => tab.Id).ToArray();
        var initialOtherSelection = independentWindow.ActiveRightPanelTab;

        Open("Files");
        Open("Diff");
        Open("Linked");
        Open("Diff");

        var changes = 0;
        workspace.InspectorTabs.CollectionChanged += (_, _) => changes++;
        var files = Tab("Files");
        var diff = Tab("Diff");
        var linked = Tab("Linked");
        workspace.MoveInspectorTab(files, diff, after: false);
        workspace.MoveInspectorTab(files, new InspectorTab("missing-synthetic-tab", "", "", false), after: false);
        Open("Diff");
        Require(changes == 0 && ReferenceEquals(Tab("Files"), files),
            "no-op moves and selecting the existing tab preserve the tab projection");

        workspace.MoveInspectorTab(linked, files, after: false);
        Require(workspace.InspectorTabs.Select(item => item.Id).SequenceEqual(["Linked", "Files", "Diff"]),
            "the actual right-panel drag command respects before/after order");
        Open("Files");
        workspace.CloseInspectorTabCommand.Execute(Tab("Files"));
        Require(workspace.ActiveRightPanelTab == "Diff" && Tab("Diff").IsSelected,
            "closing the selected middle tab chooses the neighbor at the same index");
        workspace.CloseInspectorTabCommand.Execute(Tab("Diff"));
        Require(workspace.ActiveRightPanelTab == "Linked" && Tab("Linked").IsSelected,
            "closing the last slot chooses the predecessor when one exists");
        workspace.ToggleRightPanelMaximizedCommand.Execute(null);
        workspace.CloseInspectorTabCommand.Execute(Tab("Linked"));
        Require(!workspace.IsRightPanelOpen && !workspace.IsRightPanelMaximized &&
            workspace.ActiveRightPanelTab.Length == 0 && workspace.InspectorTabs.Count == 0,
            "closing the final tab hides and unmaximizes its right panel");
        Require(independentWindow.InspectorTabs.Select(item => item.Id).SequenceEqual(initialOther) &&
            independentWindow.ActiveRightPanelTab == initialOtherSelection,
            "right-panel changes do not affect a separate workspace window instance");

        void Open(string id) => workspace.SelectInspectorTabCommand.Execute(id);
        InspectorTab Tab(string id) => workspace.InspectorTabs.Single(item => item.Id == id);
    }
}
