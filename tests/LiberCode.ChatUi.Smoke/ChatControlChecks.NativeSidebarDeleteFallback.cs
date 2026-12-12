using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarDeleteFallback()
    {
        Run(parkAsDependent: false, includeVisibleSibling: true);
        Run(parkAsDependent: true, includeVisibleSibling: true);
        Run(parkAsDependent: false, includeVisibleSibling: false);

        static void Run(bool parkAsDependent, bool includeVisibleSibling)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var fixture = Directory.CreateTempSubdirectory("libercode-delete-fallback-fixture-");
            var db = Path.Combine(fixture.FullName, "workspace.db");
            try
            {
                using var store = new SqliteOrchestrationEngine(db);
                var active = store.CreateThread("one-project", "One Project", "Disposable active conversation", Selection);
                var parked = store.CreateThread(active.ProjectId, active.ProjectName, "Parked sibling", Selection);
                var unrelated = store.CreateThread("other-project", "Other Project", "Unrelated conversation", Selection);
                var sibling = includeVisibleSibling
                    ? store.CreateThread(active.ProjectId, active.ProjectName, "Visible sibling", Selection)
                    : null;
                store.WriteComposerDraft(unrelated.ThreadId, "keep the unrelated project's unsent draft");
                store.WriteComposerDraft(parked.ThreadId, "keep the parked thread's unsent draft");
                if (sibling is not null)
                    store.WriteComposerDraft(sibling.ThreadId, "keep the fallback's unsent draft");
                if (parkAsDependent)
                {
                    var now = DateTimeOffset.UtcNow;
                    var task = new DelegatedTaskRecord("parked-fixture", sibling!.ThreadId, parked.ThreadId, parked.Title,
                        Selection, DelegationIsolation.Shared, null, DelegatedTaskState.Completed, null, now, now);
                    typeof(SqliteOrchestrationEngine).GetMethod("WriteDelegatedTask", hidden)!.Invoke(store, [task, false]);
                }
                else
                    store.WriteThreadUiStates([new(parked.ThreadId, new(false, true, false, null, true, null, null, null))]);

                var workspace = new MainWindowViewModel(store);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
                // Exercise the production persisted rows and custom ordering; make
                // the otherwise eligible-but-hidden fallback actually win on old code.
                var parkedIndex = workspace.Threads.IndexOf(workspace.Threads.Single(thread => thread.ThreadId == parked.ThreadId));
                if (parkedIndex > 0) workspace.Threads.Move(parkedIndex, 0);
                workspace.SelectThreadCommand.Execute(workspace.Threads.Single(thread => thread.ThreadId == active.ThreadId));
                var window = new MainWindow { Width = 1080, Height = 750, DataContext = workspace };
                window.Show();
                try
                {
                    Pump(260);
                    var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                    var overlay = window.FindControl<Grid>("DeleteConversationOverlay")!;
                    var activeRow = sidebar.GetVisualDescendants().OfType<Button>().FirstOrDefault(element =>
                        element.IsEffectivelyVisible && element.Classes.Contains("threadRow") &&
                        element.DataContext is ThreadRow row && row.Thread.ThreadId == active.ThreadId);
                    Require(activeRow is not null && workspace.ActiveThread?.ThreadId == active.ThreadId &&
                        workspace.Threads[0].ThreadId == parked.ThreadId,
                        "the disposable active sidebar row is selected while the ineligible record leads raw storage order");
                    if (sibling is not null)
                        Require(workspace.RecentThreads.Any(row => row.Thread.ThreadId == sibling.ThreadId),
                            "the same-project fallback sibling actually belongs to the visible native recent shelf");

                    // Initiate the existing native sidebar deletion entry and
                    // physically confirm it in the real MainWindow overlay.
                    var deletion = typeof(WorkspaceSidebar).GetMethod("ConfirmDeletion", hidden)!;
                    deletion.Invoke(sidebar, [workspace, activeRow!, new[] { active }]);
                    Await(() => overlay.IsEffectivelyVisible, "the actual native delete confirmation opens");
                    Require(store.GetThread(active.ThreadId) is not null, "opening the confirmation does not mutate the temporary database");
                    var accept = overlay.GetVisualDescendants().OfType<Button>()
                        .Single(button => button.Classes.Contains("destructive"));
                    Pump(150); // The overlay is visible before Avalonia lays out its first pointer target.
                    Require(accept.IsEffectivelyVisible && accept.Bounds.Width > 0 && accept.Bounds.Height > 0,
                        "the native confirmation button is laid out for real pointer input");
                    Click(window, accept);
                    Await(() => !overlay.IsEffectivelyVisible, "the actual pointer confirms and closes the deletion overlay");
                    Await(() => store.GetThread(active.ThreadId) is null && !overlay.IsEffectivelyVisible,
                        "the genuine confirmed native delete removes the exact disposable target");
                    Pump(100);
                    Require(workspace.ActiveThread?.ThreadId == sibling?.ThreadId,
                        "confirmed native deletion never routes to a settled or parent-only child row, or another project");
                    if (sibling is not null)
                        Require(workspace.ComposerText == "keep the fallback's unsent draft" && store.GetThread(sibling.ThreadId) is not null,
                            "the chosen visible sibling restores its untouched local draft");
                    Require(store.GetThread(parked.ThreadId) is not null && store.GetThread(unrelated.ThreadId) is not null &&
                        store.ReadComposerDraft(parked.ThreadId) == "keep the parked thread's unsent draft" &&
                        store.ReadComposerDraft(unrelated.ThreadId) == "keep the unrelated project's unsent draft",
                        "fallback filtering has no effect on the parked or other-project rows and their saved drafts");
                }
                finally
                {
                    window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
                }
            }
            finally { fixture.Delete(recursive: true); }
        }

        static void Await(Func<bool> predicate, string message)
        {
            for (var i = 0; i < 140 && !predicate(); i++) Pump(12);
            Require(predicate(), message);
        }
    }
}
