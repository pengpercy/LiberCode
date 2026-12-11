using System.Collections.Specialized;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3SidebarStableNavigation()
    {
        var seed = new InMemoryOrchestrationEngine();
        var template = seed.CreateThread("stable-navigation-fixture", "Fixture", "First fixture", Selection);
        var b = template with { ThreadId = "stable-b", Title = "Second fixture" };
        var c = template with { ThreadId = "stable-c", Title = "Third fixture" };
        var model = new MainWindowViewModel(new InMemoryOrchestrationEngine([template, b, c]), staticPreview: true);
        var before = model.RecentThreads.ToArray();
        Require(before.Length == 3, "the native recent shelf holds all fixture threads");
        var changedIndex = Array.FindIndex(before, row => row.Thread.ThreadId == b.ThreadId);
        Require(changedIndex >= 0, "test finds the real native row for the updated thread");
        var changes = new List<NotifyCollectionChangedAction>();
        model.RecentThreads.CollectionChanged += (_, args) => changes.Add(args.Action);

        model.RenameThread(b, "Second fixture renamed");
        Require(model.RecentThreads.Select(row => row.Thread.ThreadId)
            .SequenceEqual(before.Select(row => row.Thread.ThreadId)),
            "changing one label preserves native navigation order");
        Require(changes.SequenceEqual([NotifyCollectionChangedAction.Replace]) &&
            model.RecentThreads[changedIndex].Thread.Title == "Second fixture renamed" &&
            before.Select((row, index) => index == changedIndex || ReferenceEquals(row, model.RecentThreads[index])).All(same => same),
            "native update replaces only the changed title row, not its unaffected neighbors");

        changes.Clear();
        model.MarkUnread(c);
        changes.Clear();
        var unreadRows = model.RecentThreads.ToArray();
        model.MarkUnread(c);
        Require(changes.Count == 0 && model.RecentThreads
            .Select((row, index) => ReferenceEquals(row, unreadRows[index])).All(same => same),
            "replaying the same passive unread indicator does not remount navigation");

        var stale = model.Threads.Single(thread => thread.ThreadId == b.ThreadId);
        var arrived = new ChatTurnRecord("late-rename-fixture", "First user request", "Latest answer",
            Selection.Driver.ToString(), Selection.ModelId, "", "", [], []);
        var fresh = stale with { Turns = [arrived], Status = ThreadStatus.Completed, IsPinned = true };
        model.Threads[model.Threads.IndexOf(stale)] = fresh;
        model.ActiveThread = fresh;
        model.RenameThread(stale, "Updated fixture title");
        var renamed = model.Threads.Single(thread => thread.ThreadId == b.ThreadId);
        Require(renamed.Title == "Updated fixture title" && renamed.IsPinned && renamed.Status == ThreadStatus.Completed &&
            renamed.Turns.SequenceEqual([arrived]) && model.ActiveThread == renamed,
            "a native title change preserves the latest transcript, status and pin despite a stale sidebar record");
    }
}
