using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarMissingWorktree()
    {
        // Sidebar.logic.test.ts:106: local availability projection only. No Git command or checkout mutation.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string branch = "t3/task";
        const string liveBranch = "t3/available";
        var root = Directory.CreateTempSubdirectory("lc-sidebar-checkout-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "workspace.sqlite"));
            store.WriteSetting("project.location:fixture", root.CreateSubdirectory("project").FullName);
            var missing = Path.Combine(root.FullName, "absent");
            var live = root.CreateSubdirectory("available").FullName;
            var first = store.CreateThread("fixture", "Fixture", "Missing linked checkout", Selection);
            var second = store.CreateThread("fixture", "Fixture", "Available linked checkout", Selection);
            var turn = store.AppendTurn(first.ThreadId, "History", "Keep my checkout identity", Selection);
            store.WriteComposerDraft(first.ThreadId, "Keep my unsent text");
            store.WriteThreadUiStates([
                new(first.ThreadId, new(false, false, false, null, true, null, branch, missing)),
                new(second.ThreadId, new(false, false, false, null, true, null, liveBranch, live))
            ]);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = store.GetThread(first.ThreadId);
            var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
            window.Show();
            try
            {
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                WaitFor(() => CheckButton() is not null && Row(first.ThreadId) is not null && Row(second.ThreadId) is not null,
                    "the timeline's local workspace check and both sidebar rows are visible");
                Pump(130);
                VerifyAvailable(second.ThreadId, liveBranch, live);
                Require(!Directory.Exists(missing) && vm.TimelineWorkspaceFooter is { IsWarning: true, CanRecheck: true },
                    "the original checkout is absent in this temporary workspace");
                Recheck();
                Require(vm.TimelineWorkspaceFooter is { IsWarning: true, CanRecheck: true } && !Directory.Exists(missing),
                    "the explicit check reported missing without recreating the checkout");
                Pump(140);
                var gone = Menu(first.ThreadId);
                var row = (ThreadRow)Row(first.ThreadId)!.DataContext!;
                Require(!gone.Branch && !gone.Path && !gone.Create && !gone.Promote && row.Branch is null && row.Worktree is null,
                    $"Missing local checkout: copy branch={gone.Branch}, copy path={gone.Path}, new on branch={gone.Create}.");
                VerifyAvailable(second.ThreadId, liveBranch, live);
                CheckPersisted();
                Directory.CreateDirectory(missing);
                Recheck();
                WaitFor(() => vm.TimelineWorkspaceFooter is null, "the original directory is available again");
                VerifyAvailable(first.ThreadId, branch, missing);
                CheckPersisted();

                void Recheck()
                {
                    var button = CheckButton()!;
                    var checkedTarget = false;
                    button.AddHandler(Button.ClickEvent, (_, _) => checkedTarget = true, handledEventsToo: true);
                    Click(window, button);
                    WaitFor(() => checkedTarget && !vm.RecheckTimelineWorkspaceCommand.IsRunning,
                        "the real timeline workspace recheck was invoked and finished");
                }

                Button? CheckButton() => timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(item =>
                    item.IsEffectivelyVisible && item.IsEffectivelyEnabled && item.Bounds.Width > 0 &&
                    ReferenceEquals(item.Command, vm.RecheckTimelineWorkspaceCommand));

                Button? Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(item =>
                    item.IsEffectivelyVisible && item.Classes.Contains("threadRow") && item.DataContext is ThreadRow state &&
                    state.Thread.ThreadId == id && item.Bounds.Width > 0);

                (bool Branch, bool Path, bool Create, bool Promote) Menu(string id)
                {
                    var anchor = Row(id)!;
                    anchor.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = InputElement.ContextRequestedEvent });
                    Pump(100);
                    var menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single(item => item.IsOpen);
                    try
                    {
                        var items = menu.Items.OfType<MenuItem>().ToArray();
                        var copy = items.Single(item => item.Header is "复制" or "Copy").Items.OfType<MenuItem>().ToArray();
                        Require(copy.Any(item => item.Header is "会话 ID" or "Conversation ID"), "the remaining copy actions are intact");
                        return (copy.Any(item => item.Header is "分支" or "Branch"), copy.Any(item => item.Header is "路径" or "Path"),
                            items.Any(item => item.Header is "在此分支中新建会话" or "New conversation on branch"),
                            items.Any(item => item.Header is "将此文件夹设为独立项目" or "Make This Folder a Project"));
                    }
                    finally { menu.Close(); Pump(80); }
                }

                void VerifyAvailable(string id, string expectedBranch, string expectedPath)
                {
                    var current = (ThreadRow)Row(id)!.DataContext!;
                    Require(current.Branch == expectedBranch && current.Worktree == expectedPath && Menu(id) == (true, true, true, true),
                        "a present checkout retains precisely its own branch, path and native actions");
                }

                void CheckPersisted()
                {
                    var persisted = store.ReadThreadUiStates()[first.ThreadId];
                    Require(persisted.Branch == branch && persisted.WorktreePath == missing &&
                        vm.ActiveThread?.ThreadId == first.ThreadId && vm.ComposerText == "Keep my unsent text" &&
                        store.ReadComposerDraft(first.ThreadId) == vm.ComposerText &&
                        store.GetThread(first.ThreadId)!.Turns.Single().TurnId == turn.TurnId &&
                        store.ReadComposerQueue().Count == 0 && store.ListThreads().Count == 2,
                        "the check neither reassigns nor clears any saved destination, draft, or history");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
