using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen worktreeCleanup.test.ts:39,54,66. This is only the
    // registered-path advisory in a real deletion overlay; never delete.
    internal static void NativeManagedWorktreeDeletionAdvisory()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "local-worktree-deletion-advisory";
        var fixture = Directory.CreateTempSubdirectory("lc-worktree-delete-advisory-");
        try
        {
            var root = fixture.CreateSubdirectory("project").FullName;
            var first = fixture.CreateSubdirectory("tree-a").FullName;
            var second = fixture.CreateSubdirectory("tree-b").FullName;
            foreach (var path in new[] { root, first, second })
                File.WriteAllText(Path.Combine(path, "keep.txt"), path);
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"),
                ("project.location:" + projectId, root)]);
            var active = store.CreateThread(projectId, "Fixture", "Shared worktree", Selection);
            var archived = store.CreateThread(projectId, "Fixture", "Archived same worktree", Selection);
            var distinct = store.CreateThread(projectId, "Fixture", "Different worktree", Selection);
            var firstState = State(first, "feature/a");
            var secondState = State(second, "feature/b");
            store.WriteThreadUiStates([new(active.ThreadId, firstState),
                new(archived.ThreadId, State(first + Path.DirectorySeparatorChar, "feature/a") with { IsArchived = true }),
                new(distinct.ThreadId, secondState)]);
            foreach (var thread in new[] { active, archived, distinct })
                store.WriteComposerDraft(thread.ThreadId, "keep " + thread.Title);
            store.WriteManagedWorktree(projectId, Managed(first, "feature/a"));
            store.WriteManagedWorktree(projectId, Managed(second, "feature/b"));

            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1280, Height = 830, DataContext = vm };
            window.Show();
            try
            {
                window.Activate();
                Pump(200);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var overlay = window.FindControl<Grid>("DeleteConversationOverlay")!;
                var cancel = window.FindControl<Button>("CancelConversationDeletionButton")!;
                var hint = window.FindControl<TextBlock>("DeleteConversationHint")!;
                var deletion = typeof(WorkspaceSidebar).GetMethod("ConfirmDeletion", hidden)!;

                var shared = OpenAndCancel(active, [active]);
                Console.WriteLine("native worktree deletion advisory preflight: actual persisted shared local worktree, archived trailing-separator peer, deletion overlay physically cancelled");
                if (!shared.Contains("工作树", StringComparison.Ordinal) && !shared.Contains("worktree", StringComparison.OrdinalIgnoreCase))
                    Console.WriteLine("native worktree deletion advisory old outcome: real deletion overlay omits registered worktree ownership context");
                Require(Shared(shared), "native worktree deletion advisory red: the confirmation must disclose the archived same-path peer");

                var unique = OpenAndCancel(distinct, [distinct]);
                Require(Unique(unique) && !Shared(unique),
                    "another managed path does not count as a same-registered-path reference");
                var multiple = OpenAndCancel(active, [active, distinct]);
                Require(!Shared(multiple) && !Unique(multiple),
                    "multi-selection does not claim any worktree reference count");

                // A peer window changes just the persisted target binding.
                // The old mounted thread may not lend that new route a hint.
                store.WriteThreadUiStates([new(active.ThreadId, secondState)]);
                var stale = OpenAndCancel(active, [active]);
                Require(!Shared(stale) && !Unique(stale),
                    "a different persisted target path invalidates the old advisory");
                store.WriteThreadUiStates([new(active.ThreadId, firstState)]);
                Retained();
                Console.WriteLine("Native managed worktree deletion advisory: archived same-path reference, distinct path, multi/stale refusal, physical Cancel without deletion.");

                string OpenAndCancel(ThreadRecord invoker, ThreadRecord[] selection)
                {
                    // Selecting a row can replace its DataContext and remount the
                    // visual. Wait for the real owned row before AND after selection.
                    WaitFor(() => vm.IsSidebarOpen && sidebar.IsEffectivelyVisible &&
                        vm.VisibleRecentThreads.Any(row => row.Thread.ThreadId == invoker.ThreadId),
                        "the exact disposable row is in the visible native sidebar projection");
                    WaitFor(() => Row() is { } visible && OwnsPointer(visible),
                        "the exact projected row is mounted and owns pointer input");
                    if (vm.ActiveThread?.ThreadId != invoker.ThreadId)
                    {
                        Click(window, Row()!);
                        WaitFor(() => vm.ActiveThread?.ThreadId == invoker.ThreadId,
                            "the actual sidebar click selects the exact disposable conversation");
                    }
                    WaitFor(() => Row() is { } selected && OwnsPointer(selected),
                        "the exact selected native row has remounted after navigation");
                    var button = Row()!;
                    Button? Row() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(row =>
                        row.IsEffectivelyVisible && row.Bounds.Width > 0 && row.Bounds.Height > 0 &&
                        row.Classes.Contains("threadRow") &&
                        row.DataContext is ThreadRow data && data.Thread.ThreadId == invoker.ThreadId);
                    bool OwnsPointer(Button row) =>
                        window.InputHitTest(Center(row, window)) is Visual hit &&
                        (ReferenceEquals(hit, row) || row.IsVisualAncestorOf(hit));
                    var saved = store.ReadThreadUiStates().OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
                    deletion.Invoke(sidebar, [vm, button, selection]);
                    WaitFor(() => overlay.IsEffectivelyVisible && cancel.IsEffectivelyVisible &&
                        hint.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(hint.Text), "the actual deletion overlay opens");
                    var text = hint.Text!;
                    Retained();
                    WaitFor(() => window.InputHitTest(Center(cancel, window)) is Visual hit &&
                        (ReferenceEquals(hit, cancel) || cancel.IsVisualAncestorOf(hit)), "the actual Cancel button owns pointer");
                    Click(window, cancel);
                    WaitFor(() => !overlay.IsEffectivelyVisible, "physical Cancel closes the real deletion overlay");
                    Require(store.ReadThreadUiStates().OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(saved),
                        "opening and cancelling the advisory does not mutate persisted UI/worktree bindings");
                    Retained();
                    return text;
                }

                void Retained()
                {
                    var registered = store.ListManagedWorktrees(projectId).OrderBy(row => row.ProjectPath, StringComparer.Ordinal).ToArray();
                    Require(registered.Select(row => row.ProjectPath).SequenceEqual(new[] { first, second }.Order(StringComparer.Ordinal)) &&
                        registered.All(row => row.ProjectRoot == root && row.Checkouts.Length == 1 && row.Links.Length == 0) &&
                        registered.All(row => row.Checkouts[0].Source == root && row.Checkouts[0].Path == row.ProjectPath),
                        "no managed record or checkout descriptor changes");
                    foreach (var thread in new[] { active, archived, distinct })
                        Require(store.GetThread(thread.ThreadId) is { Turns.Count: 0 } &&
                            store.ReadComposerDraft(thread.ThreadId) == "keep " + thread.Title,
                            "all actual local rows and unsent drafts remain");
                    foreach (var path in new[] { root, first, second })
                        Require(Directory.EnumerateFileSystemEntries(path).SequenceEqual([Path.Combine(path, "keep.txt")]) &&
                            File.ReadAllText(Path.Combine(path, "keep.txt")) == path,
                            "all registered/source directories and sentinel bytes remain unchanged");
                }
                static bool Shared(string text) =>
                    (text.Contains("另有 1 个已保存会话使用相同登记工作树路径", StringComparison.Ordinal) ||
                     text.Contains("1 other saved conversations use the same registered worktree path", StringComparison.Ordinal)) &&
                    Retention(text);
                static bool Unique(string text) =>
                    (text.Contains("没有发现其他已保存会话使用相同登记工作树路径", StringComparison.Ordinal) ||
                     text.Contains("No other saved conversation was found using the same registered worktree path", StringComparison.Ordinal)) &&
                    Retention(text);
                static bool Retention(string text) =>
                    text.Contains("本次删除不会直接移除工作树；自动清理仍遵循项目现有设置。", StringComparison.Ordinal) ||
                    text.Contains("This deletion does not directly remove the worktree; existing project cleanup settings still apply.", StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            ThreadUiState State(string path, string branch) => new(false, false, false, null, true, null, branch, path);
            ManagedProjectWorktree Managed(string path, string branch) => new(path, root, path, branch, "HEAD",
                [new(root, path, new string('a', 40), "none", null)], []);
        }
        finally { fixture.Delete(recursive: true); }
    }
}
