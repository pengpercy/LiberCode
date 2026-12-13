using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen Sidebar.logic.test.ts:897 through an actual cross-project transcript link.
    internal static void NativeScopedRouteReveal()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-scoped-route-");
        try
        {
            var database = Path.Combine(directory.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(database);
            foreach (var project in new[] { "route-left", "route-right" })
                store.WriteSetting("project.location:" + project, directory.CreateSubdirectory(project).FullName);
            var owner = store.CreateThread("route-left", "Same title", "Origin", Selection);
            var target = store.CreateThread("route-right", "Same title", "Other project", Selection);
            var preceding = new List<string> { owner.ThreadId };
            for (var i = 0; i < 24; i++)
                preceding.Add(store.CreateThread(owner.ProjectId, "Same title", $"Other row {i}", Selection).ThreadId);
            store.WriteThreadUiStates(preceding.Select((id, index) => new KeyValuePair<string, ThreadUiState>(
                id, new(false, false, false, null, true, index, null, null))).ToArray());
            store.AppendTurn(owner.ThreadId, "Open existing conversation",
                $"[Local conversation](t3-thread://v2/local/{target.ThreadId})", Selection);
            store.WriteComposerDraft(owner.ThreadId, "Source draft");
            store.WriteComposerDraft(target.ThreadId, "Destination draft");
            store.WriteSetting(SidebarProjectScope.SettingKey, owner.ProjectId);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(owner.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm.Settings, null);
            var sidebar = new WorkspaceSidebar { DataContext = vm, Width = 365 };
            var timeline = new MessagesTimeline { DataContext = vm };
            DockPanel.SetDock(sidebar, Dock.Left);
            var window = new Window { Width = 1080, Height = 545, DataContext = vm,
                Content = new DockPanel { Children = { sidebar, timeline } } };
            var external = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, external.Add);
            window.Show();
            try
            {
                Pump(250);
                var scroll = Rows().First().FindAncestorOfType<ScrollViewer>()!;
                var viewport = Rows().First().FindAncestorOfType<ScrollContentPresenter>()!;
                vm.ToggleThreadSelection(owner);
                Pump(90);
                Require(vm.IsBatchSelection && vm.HasProjectFilter && vm.RecentThreads.Count == preceding.Count &&
                    !Rows().Any(row => Id(row) == target.ThreadId) && scroll.ScrollBarMaximum.Y > 120 &&
                    vm.ActiveThread?.ThreadId == owner.ThreadId && vm.ComposerText == "Source draft",
                    "the scoped sidebar omits the other project even with identical project names");
                var link = timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.Name == "NativeThreadLink" && button.IsEffectivelyVisible && button.IsEnabled);
                Click(window, link, settleMs: 240);
                Require(vm.ActiveThread?.ThreadId == target.ThreadId && vm.ComposerText == "Destination draft" &&
                    !vm.IsBatchSelection && external.Count == 0,
                    "the local link routed to the exact hidden conversation before checking its sidebar row");
                Require(!vm.HasProjectFilter && vm.RecentThreads.Last().Thread.ThreadId == target.ThreadId &&
                    vm.RecentThreads.Last().IsSelected,
                    "a new route widens the project scope and mounts the selected destination row");
                bool Revealed() => Rows().SingleOrDefault(row => Id(row) == target.ThreadId) is { } button &&
                    button.TranslatePoint(default, viewport) is { } top && top.Y >= -0.5 &&
                    top.Y + button.Bounds.Height <= viewport.Bounds.Height + 0.5;
                for (var tick = 0; tick < 20 && !Revealed(); tick++) Pump(20);
                Require(Revealed() && scroll.Offset.Y > 100, "the newly mounted row is revealed inside its real viewport");
                using (var reopened = new SqliteOrchestrationEngine(database))
                    Require(reopened.ReadSetting(SidebarProjectScope.SettingKey) == "" &&
                        reopened.ReadComposerDraft(owner.ThreadId) == "Source draft" &&
                        reopened.ReadComposerDraft(target.ThreadId) == "Destination draft" &&
                        reopened.GetThread(owner.ThreadId)!.Turns.Count == 1 &&
                        reopened.GetThread(target.ThreadId)!.Turns.Count == 0 && reopened.ReadComposerQueue().Count == 0,
                        "only the widened preference persists, without mutating drafts, sending or queueing");

                vm.ToggleProjectFilter(owner);
                vm.SelectThreadCommand.Execute(target);
                Pump(70);
                Require(vm.HasProjectFilter && store.ReadSetting(SidebarProjectScope.SettingKey) == owner.ProjectId,
                    "reselecting a current conversation cannot erase a subsequently chosen project filter");
                vm.SelectThreadCommand.Execute(owner);
                vm.SearchQuery = "Origin";
                vm.SelectThreadCommand.Execute(target);
                Pump(110);
                Require(vm.IsSearchingThreads && vm.HasProjectFilter &&
                    store.ReadSetting(SidebarProjectScope.SettingKey) == owner.ProjectId,
                    "a route while searching does not silently widen the search scope");

                IEnumerable<Button> Rows() => sidebar.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.Classes.Contains("threadRow") && button.IsEffectivelyVisible && button.DataContext is ThreadRow);
                static string Id(Button row) => ((ThreadRow)row.DataContext!).Thread.ThreadId;
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm, null);
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
