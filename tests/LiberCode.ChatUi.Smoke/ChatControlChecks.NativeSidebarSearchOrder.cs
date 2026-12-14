using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarSearchOrder()
    {
        var store = new InMemoryOrchestrationEngine();
        var home = store.CreateThread("home", "Home", "Current", Selection);
        var late = store.CreateThread("local", "Fixture", "Late", Selection);
        for (var i = 0; i < 12; i++)
        {
            var thread = store.CreateThread("local", "Fixture", $"Journal {i}", Selection);
            store.AppendTurn(thread.ThreadId, "Not this turn", "", Selection);
            store.AppendTurn(thread.ThreadId, $"rustic archive {i}", "", Selection);
        }
        var vm = new MainWindowViewModel(store, staticPreview: true) { ActiveThread = home, IsSidebarOpen = true };
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 470, Height = 790, Content = sidebar };
        var field = sidebar.FindControl<TextBox>("ThreadSearchField")!;
        var results = sidebar.FindControl<ItemsControl>("ThreadSearchList")!;
        window.Show();
        try
        {
            Pump(100);
            field.Focus();
            field.Text = "rust";
            Await(() => !vm.IsSearchingMessages && vm.SearchResults.Count == 12, "twelve message-only hits settle");
            Press(Key.Down, PhysicalKey.ArrowDown);
            var shown = vm.SearchResults.ToArray();
            var chosen = shown[1];
            var thread = chosen.Row.Thread;
            var button = results.GetVisualDescendants().OfType<Button>().Single(b => ReferenceEquals(b.DataContext, chosen));
            Require(chosen.IsHighlighted && button.Classes.Contains("selected") && button.IsEffectivelyVisible &&
                chosen.Message?.TurnId == thread.Turns[1].TurnId, "Down highlights the second transcript hit");
            var point = Center(button, window);
            window.MouseMove(point);

            // A stronger message arrives for the current query through a new
            // loaded thread snapshot, without typing or changing the search.
            store.AppendTurn(late.ThreadId, "rust", "", Selection);
            Replace(late, store.GetThread(late.ThreadId)!);
            Require(vm.IsSearchingMessages && vm.SearchResults.SequenceEqual(shown) && chosen.IsHighlighted,
                "a same-query transcript refresh keeps the selected message rows while searching");
            Await(() => !vm.IsSearchingMessages && vm.SearchResults.Count == 13, "late transcript arrives");
            Require(vm.SearchResults.Take(12).SequenceEqual(shown) && vm.SearchResults[^1].Row.Thread.ThreadId == late.ThreadId &&
                chosen.IsHighlighted && button.IsAttachedToVisualTree() && Center(button, window) == point,
                "a stronger late match follows the held rows without moving the mounted target");
            Press(Key.Enter, PhysicalKey.Enter);
            Await(() => vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ActiveThreadFindHit is { IsUser: true } hit &&
                hit.TurnId == thread.Turns[1].TurnId, "Enter opens the highlighted conversation at its own turn");

            vm.SelectThreadCommand.Execute(home);
            var states = (IDictionary<string, ThreadUiState>)typeof(MainWindowViewModel)
                .GetField("_threadUiStates", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
            states[thread.ThreadId] = new(false, false, false, null, true, null, "feature/fresh", "/fixture/updated");
            vm.MarkUnread(thread);
            Await(() => !vm.IsSearchingMessages, "checkout metadata refresh completes");
            var updated = vm.SearchResults.Single(r => r.Row.Thread.ThreadId == thread.ThreadId);
            Require(!ReferenceEquals(updated, chosen) && updated.IsHighlighted && updated.Message == chosen.Message &&
                updated.Row.Branch == "feature/fresh" && updated.Row.Worktree == "/fixture/updated",
                "a changed checkout refreshes the hover owner without moving the message highlight");
            field.Focus();
            field.Text = "";
            field.Text = "rust";
            Await(() => !vm.IsSearchingMessages && vm.SearchResults.Count == 13, "a fresh search completes");
            Require(vm.SearchResults[0].Row.Thread.ThreadId == late.ThreadId, "a new search unlocks the natural ranking");
            var old = vm.SearchResults.Single(r => r.Row.Thread.ThreadId == thread.ThreadId);
            Replace(thread, thread with { Turns = [thread.Turns[0], thread.Turns[1] with { UserMessage = "replaced" }] });
            Require(!vm.SearchResults.Contains(old), "a replaced message with the same turn id is immediately retired");
            vm.OpenSearchResultCommand.Execute(old);
            var archived = vm.SearchResults.First(r => r.Row.Thread.ThreadId != late.ThreadId);
            vm.RemoveThreads([archived.Row.Thread], archive: true);
            vm.OpenSearchResultCommand.Execute(archived);
            Require(!vm.SearchResults.Contains(archived) && vm.ActiveThread?.ThreadId == home.ThreadId,
                "a removed result cannot be opened through a captured command");
            Await(() => !vm.IsSearchingMessages && vm.SearchResults.Count == 11, "the latest search alone publishes");
            Require(vm.SearchResults.All(r => r.Row.Thread.ThreadId != archived.Row.Thread.ThreadId &&
                r.Row.Thread.ThreadId != thread.ThreadId), "old matches do not return from an earlier query task");
            var foreign = vm.SearchResults.First();
            vm.ToggleProjectFilter(home);
            vm.OpenSearchResultCommand.Execute(foreign);
            Require(vm.SearchResults.Count == 0 && vm.ActiveThread?.ThreadId == home.ThreadId,
                "a changed project scope immediately releases retained transcript results");
            field.Text = "unrelated";
            Await(() => !vm.IsSearchingMessages, "changed term completes");
            Require(vm.SearchResults.Count == 0, "no stale results after changing terms");
        }
        finally { window.Close(); }

        SidebarSearchLateCapacity();
        SidebarSearchOlderOrder();
        SidebarSearchHeldSave(revoke: true);
        SidebarSearchHeldSave(revoke: false);

        void Replace(ThreadRecord prior, ThreadRecord current)
        {
            var index = vm.Threads.IndexOf(vm.Threads.Single(item => item.ThreadId == prior.ThreadId));
            vm.Threads[index] = current;
            vm.MarkUnread(current);
        }

        void Press(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
            Pump(50);
        }

        static void Await(Func<bool> ready, string explanation)
        {
            for (var i = 0; !ready() && i < 300; i++) Pump(20);
            Require(ready(), explanation);
        }
    }

    private static void SidebarSearchLateCapacity()
    {
        var store = new InMemoryOrchestrationEngine();
        var late = Enumerable.Range(0, 5).Select(i => store.CreateThread("p", "Local", $"Pending {i}", Selection)).ToArray();
        for (var i = 0; i < 55; i++)
        {
            var thread = store.CreateThread("p", "Local", $"Log {i}", Selection);
            store.AppendTurn(thread.ThreadId, $"rustic note {i}", "", Selection);
        }
        var vm = new MainWindowViewModel(store, staticPreview: true);
        vm.SearchQuery = "rust";
        WaitFor(() => !vm.IsSearchingMessages && vm.SearchResults.Count == 50, "the ordinary message budget is fifty");
        var visible = vm.SearchResults.ToArray();
        foreach (var thread in late)
        {
            store.AppendTurn(thread.ThreadId, "rust", "", Selection);
            vm.Threads[vm.Threads.IndexOf(thread)] = store.GetThread(thread.ThreadId)!;
        }
        vm.MarkUnread(late[0]);
        WaitFor(() => !vm.IsSearchingMessages && vm.SearchResults.Count == 53, "at most three late arrivals gain slots");
        var ids = late.Select(t => t.ThreadId).ToHashSet();
        Require(vm.SearchResults.Take(50).SequenceEqual(visible) &&
            vm.SearchResults.Skip(50).All(row => ids.Contains(row.Row.Thread.ThreadId)),
            "new leaders do not evict held results even when the ordinary cutoff is full");
        vm.SearchQuery = "";
    }

    private static void SidebarSearchOlderOrder()
    {
        var fixture = Directory.CreateTempSubdirectory("lc-search-older-order-");
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.CreateSubdirectory("empty").FullName);
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "shelf.db"));
            store.WriteSetting("project.location:p", fixture.CreateSubdirectory("local").FullName);
            var now = DateTimeOffset.UtcNow;
            var titles = Enumerable.Range(0, ThreadSearchQuery.SidebarTitleLimit)
                .Select(i => store.CreateThread("p", "Local", $"rust {i}", Selection)).ToArray();
            var older = Enumerable.Range(0, 13).Select(i => store.CreateThread("p", "Local", $"Field {i}", Selection)).ToArray();
            foreach (var thread in older.Take(12)) store.AppendTurn(thread.ThreadId, "rustic diary", "", Selection);
            var active = store.CreateThread("p", "Local", "Ordinary", Selection);
            store.AppendTurn(active.ThreadId, "rustic report", "", Selection);
            store.WriteThreadUiStates(titles.Select(t => State(t, now)).Concat(older.Select(t => State(t, now.AddMonths(-6)))));
            var vm = new MainWindowViewModel(store);
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            try
            {
                vm.SearchQuery = "rust";
                WaitFor(() => !vm.IsSearchingMessages && vm.SearchResults.Count == 63, "fifty titles, twelve older and one ordinary");
                var title = vm.SearchResults[0];
                var held = vm.SearchResults.Where(r => r.Message is not null).ToArray();
                Require(held.Length == 13 && held.Take(12).All(r => r.Row.Thread.IsSettled) &&
                    held[^1].Row.Thread.ThreadId == active.ThreadId, "the supplemental slice precedes ordinary hits initially");
                var id = older[^1].ThreadId;
                store.AppendTurn(id, "rust", "", Selection);
                var index = vm.Threads.IndexOf(vm.Threads.Single(t => t.ThreadId == id));
                vm.Threads[index] = store.GetThread(id)! with { IsSettled = true };
                vm.MarkUnread(vm.Threads[index]);
                WaitFor(() => !vm.IsSearchingMessages && vm.SearchResults.Count == 64, "late older hit enters the results");
                Require(ReferenceEquals(vm.SearchResults[0], title) && vm.SearchResults.Skip(50).Take(13).SequenceEqual(held) &&
                    vm.SearchResults[^1].Row.Thread.ThreadId == id, "a stronger older hit respects both groups of held targets");
                vm.SearchQuery = "";
            }
            finally
            {
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm, null);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            fixture.Delete(recursive: true);
        }

        static KeyValuePair<string, ThreadUiState> State(ThreadRecord thread, DateTimeOffset date) =>
            new(thread.ThreadId, new(false, true, false, null, true, null, null, null) { SettledAt = date });
    }

    private static void SidebarSearchHeldSave(bool revoke)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-search-held-edit-");
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.CreateSubdirectory("empty").FullName);
            var root = fixture.CreateSubdirectory("workspace").FullName;
            var file = Path.Combine(root, "draft.txt");
            File.WriteAllText(file, "original");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "local.db"));
            store.WriteSetting("project.location:p", root);
            var home = store.CreateThread("p", "Local", "Current", Selection);
            var destination = store.CreateThread("p", "Local", revoke ? "Other" : "rust title", Selection);
            var unrelated = store.CreateThread("p", "Local", "Unrelated", Selection);
            store.AppendTurn(destination.ThreadId, "rust", "", Selection);
            var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.SelectThreadCommand.Execute(home);
            var window = new MainWindow { Width = 1220, Height = 820, DataContext = vm };
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writes = 0;
            try
            {
                window.Show();
                window.Activate();
                Pump(220);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var field = sidebar.FindControl<TextBox>("ThreadSearchField")!;
                field.Text = "rust";
                WaitFor(() => !vm.IsSearchingMessages && vm.SearchResults.Count == 1, "one search target before the inspector save");
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("draft.txt", file, null, "", ""));
                var edit = inspector.FindControl<Button>("EditInspectorText")!;
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == file && vm.CanStartInspectorTextEdit &&
                    edit.IsEffectivelyVisible && edit.IsEffectivelyEnabled && edit.Bounds.Width > 0 &&
                    window.InputHitTest(Center(edit, window)) is Visual hit && (hit == edit || edit.IsVisualAncestorOf(hit)),
                    "native Edit is available");
                Click(window, edit);
                var editor = inspector.FindControl<TextBox>("InspectorTextEditor")!;
                WaitFor(() => vm.IsInspectorTextEditing && editor.Text == "original", "native editor opened");
                Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = Save;
                typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(vm, writer);
                editor.Text = "save exactly once";
                var selection = vm.SearchResults.Single();
                Require((selection.Message is not null) == revoke, "the fixture owns the intended title or message");
                var opening = vm.OpenSearchResultCommand.ExecuteAsync(selection);
                WaitFor(() => writes == 1 && !opening.IsCompleted, "search navigation waits for the real inspector save");
                if (revoke) vm.RemoveThreads([destination], archive: true);
                else
                {
                    store.AppendTurn(unrelated.ThreadId, "rust", "", Selection);
                    var index = vm.Threads.IndexOf(vm.Threads.Single(t => t.ThreadId == unrelated.ThreadId));
                    vm.Threads[index] = store.GetThread(unrelated.ThreadId)!;
                    vm.MarkUnread(vm.Threads[index]);
                    WaitFor(() => !vm.IsSearchingMessages && vm.SearchResults.Count == 2, "another message joins during the save");
                    Require(ReferenceEquals(vm.SearchResults[0], selection) && !opening.IsCompleted,
                        "the unchanged title retains ownership during the pending save");
                }
                release.SetResult();
                WaitFor(() => opening.IsCompleted && !vm.IsSavingInspectorText, "the released save completes");
                Require(opening.IsCompletedSuccessfully && writes == 1 && File.ReadAllText(file) == "save exactly once" &&
                    !vm.IsThreadFindOpen, "the inspector save is neither lost nor duplicated");
                Require(revoke ? vm.ActiveThread?.ThreadId == home.ThreadId && vm.SearchResults.Count == 0 :
                    vm.ActiveThread?.ThreadId == destination.ThreadId,
                    "a held selection rejects an archived message but commits an unchanged title");

                async Task<WorkspaceTextSaveOutcome> Save(WorkspaceTextSnapshot snapshot, string content, CancellationToken token)
                {
                    writes++;
                    await release.Task.WaitAsync(token);
                    return await WorkspaceTextEdit.SaveAsync(snapshot, content, token);
                }
            }
            finally
            {
                release.TrySetResult();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            fixture.Delete(recursive: true);
        }
    }
}
