using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeSidePaneDestination()
    {
        var engine = new InMemoryOrchestrationEngine();
        var parent = engine.CreateThread("side-pane-fixture", "Fixture", "Synthetic parent", Selection);
        var related = engine.CreateThread(parent.ProjectId, "Fixture", "Synthetic side thread", Selection);
        var separate = engine.CreateThread(parent.ProjectId, "Fixture", "Other workspace selection", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = parent };
        var independent = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = separate };
        var independentState = (independent.ActiveRightPanelTab,
            independent.InspectorTabs.Select(tab => tab.Id).ToArray());

        SelectRelated();
        var pane = workspace.InspectorTabs.Single(tab => tab.Id == "Side Thread");
        SelectRelated();
        Require(ReferenceEquals(pane, workspace.InspectorTabs.Single(tab => tab.Id == "Side Thread")),
            "repeating a same-pane selection preserves the existing projected tab");
        workspace.SelectInspectorTabCommand.Execute("Linked");
        var before = workspace.InspectorTabs.Select(tab => tab.Id).ToArray();
        SelectRelated();
        Require(workspace.InspectorTabs.Select(tab => tab.Id).SequenceEqual(before),
            "returning to the related destination preserves the existing tab order and adds no duplicates");
        Require(independent.ActiveThread?.ThreadId == separate.ThreadId && independent.SideThread is null &&
                independent.ActiveRightPanelTab == independentState.ActiveRightPanelTab &&
                independent.InspectorTabs.Select(tab => tab.Id).SequenceEqual(independentState.Item2),
            "side pane selection remains independent from another workspace with the same in-memory records");
        Require(engine.GetThread(parent.ThreadId)!.Turns.Count == 0 && engine.GetThread(related.ThreadId)!.Turns.Count == 0,
            "selecting the pane only projects existing rows; it constructs and sends no messages");

        void SelectRelated()
        {
            workspace.OpenRelatedThreadCommand.Execute(related);
            Require(workspace.ActiveThread?.ThreadId == parent.ThreadId &&
                    workspace.SideThread?.ThreadId == related.ThreadId && workspace.SideThreadTitle == related.Title &&
                    workspace.ActiveRightPanelTab == "Side Thread" &&
                    workspace.InspectorTabs.Single(tab => tab.Id == "Side Thread").IsSelected,
                "selecting an existing related record chooses the side tab without replacing the main pane");
        }
    }
}
