using System.Collections.Specialized;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeSidebarSelectionRows()
    {
        var store = new InMemoryOrchestrationEngine();
        var threads = Enumerable.Range(0, 4)
            .Select(i => store.CreateThread("selection-rows-fixture", "Fixture", $"Synthetic row {i}", Selection)).ToArray();
        var workspace = new MainWindowViewModel(store, staticPreview: true) { ActiveThread = threads[0] };
        var original = workspace.RecentThreads.ToDictionary(row => row.Thread.ThreadId);
        var replaced = new List<string>();
        workspace.RecentThreads.CollectionChanged += (_, args) =>
        {
            Require(args.Action == NotifyCollectionChangedAction.Replace && args.NewItems?[0] is ThreadRow,
                "the existing shelf replaces changed entries without resetting or moving the collection");
            replaced.Add(((ThreadRow)args.NewItems![0]!).Thread.ThreadId);
        };

        workspace.SelectThreadCommand.Execute(threads[1]);
        var navigated = workspace.RecentThreads.ToDictionary(row => row.Thread.ThreadId);
        Require(workspace.ActiveThread?.ThreadId == threads[1].ThreadId &&
            !navigated[threads[0].ThreadId].IsSelected && navigated[threads[1].ThreadId].IsSelected &&
            replaced.Count == 2 && replaced.ToHashSet().SetEquals([threads[0].ThreadId, threads[1].ThreadId]) &&
            ReferenceEquals(original[threads[2].ThreadId], navigated[threads[2].ThreadId]) &&
            ReferenceEquals(original[threads[3].ThreadId], navigated[threads[3].ThreadId]),
            "visible selection replaces only the former and current rows, not the untouched neighbors");

        replaced.Clear();
        workspace.ToggleThreadSelection(threads[3]);
        Require(workspace.ActiveThread?.ThreadId == threads[1].ThreadId &&
            workspace.RecentThreads.Single(row => row.Thread.ThreadId == threads[3].ThreadId).IsBatchSelected &&
            replaced.SequenceEqual([threads[3].ThreadId]),
            "a local batch-selection toggle updates only its target without navigating");

        var history = new InMemoryOrchestrationEngine();
        var first = history.CreateThread("sidebar-route-fixture", "Fixture", "First", Selection);
        var second = history.CreateThread("sidebar-route-fixture", "Fixture", "Second", Selection);
        history.AppendTurn(first.ThreadId, "First question", "First answer", Selection);
        history.AppendTurn(second.ThreadId, "Second question", "Second answer", Selection);
        var withHistory = new MainWindowViewModel(history, staticPreview: true);
        withHistory.SelectThreadCommand.Execute(first);
        var openings = new List<string>();
        const System.Reflection.BindingFlags hidden =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(MainWindowViewModel).GetEvent("SidebarConversationOpening", hidden)!.GetAddMethod(nonPublic: true)!
            .Invoke(withHistory, [(Action<string>)openings.Add]);
        var row = withHistory.RecentThreads.Single(item => item.Thread.ThreadId == second.ThreadId);
        var switched = (Task<bool>)typeof(MainWindowViewModel).GetMethod("SelectSidebarThread", hidden)!
            .Invoke(withHistory, [row])!;
        Require(switched.IsCompletedSuccessfully && switched.Result &&
            withHistory.ActiveThread?.ThreadId == second.ThreadId && openings.SequenceEqual([second.ThreadId]),
            "The draft-guarded sidebar route preserves the native conversation-opening signal.");
        withHistory.SelectThreadCommand.Execute(first);
        Require(withHistory.ActiveThread?.ThreadId == first.ThreadId && openings.SequenceEqual([second.ThreadId]),
            "A command navigation is guarded without pretending it was a sidebar click.");

    }
}
