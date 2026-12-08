using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void SidebarTagGoal()
    {
        LocalThreadCommands();
        LocalAgentActivity();
        var folder = Directory.CreateTempSubdirectory("libercode-sidebar-tags-");
        try
        {
            var database = Path.Combine(folder.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            var first = store.CreateThread("alpha", "Same project label", "Same match", Selection);
            var folded = store.CreateThread("alpha", "Same project label", "Same match", Selection);
            var remote = store.CreateThread("beta", "Same project label", "Same match", Selection);
            var archived = store.CreateThread("alpha", "Same project label", "Same match", Selection);
            store.SetThreadTag(first.ThreadId, "Review", true);
            store.SetThreadTag(folded.ThreadId, "review", true);
            store.SetThreadTag(remote.ThreadId, "Review", true);
            store.SetThreadTag(archived.ThreadId, "Review", true);
            store.SetThreadTag(archived.ThreadId, "Archive only", true);
            store.WriteThreadUiStates([
                new KeyValuePair<string, ThreadUiState>(archived.ThreadId, new(false, false, true, null, true, null, null, null))
            ]);

            var workspace = new MainWindowViewModel(store) { ActiveThread = first };
            var sidebar = new WorkspaceSidebar { DataContext = workspace };
            var window = new Window { Width = 450, Height = 750, Content = sidebar };
            window.Show();
            try
            {
                Pump(280);
                var filter = sidebar.FindControl<Button>("SidebarTagFilterButton")!;
                Require(filter.IsEffectivelyVisible && workspace.RecentThreads.Count == 3,
                    "the actual persistent sidebar exposes its tag filter but not archived rows");
                var menu = OpenMenu();
                Require(menu.Items.OfType<MenuItem>().Select(item => item.Header).OfType<string>().SequenceEqual(
                    ["清除会话标签筛选", "Review", "review", "隐藏带标签的会话"]),
                    "menu retains distinct case and excludes archived-only labels");
                Choose(menu, "Review");
                Require(workspace.HasSidebarTagFilter && workspace.RecentThreads.Select(row => row.Thread.ThreadId)
                    .ToHashSet().SetEquals([first.ThreadId, remote.ThreadId]) &&
                    workspace.ActiveThread?.ThreadId == first.ThreadId,
                    "tag selects exact stored IDs without changing the active conversation");
                Require(filter.Classes.Contains("selected"), "selector shows a persistent active state");

                workspace.ToggleProjectFilter(first);
                Require(workspace.RecentThreads.Single().Thread.ThreadId == first.ThreadId,
                    "tag selection intersects a project scope even when project names agree");
                workspace.SelectThreadCommand.Execute(remote);
                var threadCount = store.ListThreads().Count;
                workspace.OpenNewThreadCommand.Execute(null);
                Require(workspace.IsNewThreadOpen && workspace.NewThreadProject?.Id == first.ProjectId &&
                    workspace.ActiveThread?.ThreadId == remote.ThreadId && store.ListThreads().Count == threadCount,
                    "new-thread chooser uses the one exact scoped project without switching or creating a thread");
                workspace.CloseOverlayCommand.Execute(null);
                workspace.SelectThreadCommand.Execute(first);
                var search = sidebar.FindControl<TextBox>("ThreadSearchField")!;
                search.Text = "Same match";
                Pump(180);
                Require(workspace.SearchResults.Single().Row.Thread.ThreadId == first.ThreadId,
                    "real sidebar search recognizes only the current exact tag and project intersection");
                workspace.ToggleThreadSelection(first);
                Require(workspace.IsBatchSelection, "the visible thread can still be selected");
                Choose(OpenMenu(), "review");
                Require(workspace.SearchResults.Single().Row.Thread.ThreadId == folded.ThreadId && !workspace.IsBatchSelection &&
                    workspace.ActiveThread?.ThreadId == first.ThreadId,
                    "switching tags cancels hidden selections without changing active chat or clearing search");
                search.Text = "";
                Pump(120);
                Require(workspace.RecentThreads.Single().Thread.ThreadId == folded.ThreadId,
                    "clearing search retains the chosen tag");
                Choose(OpenMenu(), "清除会话标签筛选");
                Require(workspace.RecentThreads.Select(row => row.Thread.ThreadId).ToHashSet().SetEquals([first.ThreadId, folded.ThreadId]) &&
                    store.ReadSetting("workspace.sidebar.thread-tag") == "",
                    "reset clears only the tag, not the project, with no archive widening");
                ToggleHidden("Review");
                Require(workspace.RecentThreads.Single().Thread.ThreadId == folded.ThreadId &&
                    filter.Classes.Contains("selected") &&
                    store.ReadSetting("workspace.sidebar.hidden-thread-tags") == "Review",
                    "native hide menu excludes exact matches only, independently of the include choice");
                search.Text = "Same match";
                Pump(180);
                Require(workspace.SearchResults.Single().Row.Thread.ThreadId == folded.ThreadId,
                    "native search does not return a thread hidden by its exact tag");
                search.Text = "";
                Pump(120);
                ToggleHidden("review");
                Require(workspace.ShowEmptySidebarTagFilter && workspace.RecentThreads.Count == 0,
                    "multiple exact hidden tags can leave the sidebar empty without restoring hidden rows");
                ToggleHidden("review");
                Choose(OpenMenu(), "review");
                var edit = typeof(MainWindowViewModel).GetMethod("SetThreadTag",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                Task.Run(() => edit.Invoke(workspace, [folded.ThreadId, "review", false])).GetAwaiter().GetResult();
                Pump(100);
                Require(workspace.ShowEmptySidebarTagFilter && workspace.SidebarTagFilter == "review",
                    "an off-UI-thread edit refreshes the current filter without widening an empty scope");
                Task.Run(() => edit.Invoke(workspace, [folded.ThreadId, "review", true])).GetAwaiter().GetResult();
                Pump(100);
                Require(workspace.RecentThreads.Single().Thread.ThreadId == folded.ThreadId,
                    "restoring a tag selects its row again");
            }
            finally { window.Close(); }

            using var reopened = new SqliteOrchestrationEngine(database);
            var restored = new MainWindowViewModel(reopened);
            Require(restored.RecentThreads.Single().Thread.ThreadId == folded.ThreadId && restored.SidebarTagFilter == "review",
                "project and tag preferences both regain their exact selection after reopen");
            Require(reopened.ReadSetting("workspace.sidebar.hidden-thread-tags") == "Review" &&
                restored.HasSidebarTagScope && restored.RecentThreads.Single().Thread.ThreadId == folded.ThreadId,
                "independent native hide choice survives reopening the persistent application profile");
            reopened.WriteSetting("workspace.sidebar.hidden-thread-tags", "Review\nreview");
            var allHidden = new MainWindowViewModel(reopened);
            Require(allHidden.ShowEmptySidebarTagFilter && allHidden.ActiveThread is null,
                "startup never uses a hidden row as its fallback conversation");
            reopened.WriteSetting("workspace.sidebar.hidden-thread-tags", "Review");
            var goalRuntime = new MainWindowViewModel(reopened) { ActiveThread = first };
            const string objective = "Verify the local tray without sending anything";
            reopened.SetThreadGoal(first.ThreadId, null, objective);
            var composer = new Composer { DataContext = goalRuntime };
            var composeWindow = new Window { Width = 550, Height = 420, Content = composer };
            composeWindow.Show();
            try
            {
                Pump(180);
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var menu = input.ContextMenu!;
                menu.Open(input);
                Pump(60);
                var recommendation = menu.Items.OfType<MenuItem>().Single(item => item.Name == "RecommendedComposerPrompts")
                    .Items.OfType<MenuItem>().Single(item => item.Name == "RecommendedPrompt_savedGoal");
                Require(recommendation.IsVisible, "saved objective has an explicit contextual recommendation");
                recommendation.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                Pump(140);
                Require(goalRuntime.ComposerText.Contains(objective, StringComparison.Ordinal) &&
                    reopened.ReadComposerDraft(first.ThreadId) == goalRuntime.ComposerText &&
                    reopened.GetThread(first.ThreadId)!.Turns.Count == 0 && reopened.ReadComposerQueue().Count == 0,
                    "clicking the goal recommendation fills the visible and durable draft only, with no turn or queue entry");
            }
            finally { composeWindow.Close(); }

            ContextMenu OpenMenu()
            {
                var anchor = sidebar.FindControl<Button>("SidebarTagFilterButton")!;
                Click(window, anchor, 100);
                return anchor.ContextMenu ?? throw new InvalidOperationException("The real tag filter menu did not open.");
            }

            void ToggleHidden(string label)
            {
                var menu = OpenMenu();
                var hide = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, "隐藏带标签的会话"));
                hide.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, label))
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                Pump(180);
            }

            void Choose(ContextMenu menu, string label)
            {
                var item = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, label));
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                Pump(180);
            }
        }
        finally { folder.Delete(recursive: true); }
        Console.WriteLine("Sidebar tags and goal recommendations: exact identity, project/search/archive, reopen, and draft-only selection.");
    }
}
