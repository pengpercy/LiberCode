using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeBranchOccupancy()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-native-branch-occupancy-");
        var root = fixture.CreateSubdirectory("main").FullName;
        var linked = Path.Combine(fixture.FullName, "different checkout");
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git(root, "init", "-qb", "main");
            Git(root, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "--allow-empty", "-qm", "base");
            Git(root, "branch", "feature/available");
            Git(root, "worktree", "add", "-qb", "feature/linked", "--", linked);
            var previous = Path.Combine(fixture.FullName, "worktree-b");
            Git(root, "worktree", "add", "-qb", "previous", "--", previous);
            Git(root, "branch", "alternate");
            File.WriteAllText(Path.Combine(previous, "keep.txt"), "uncommitted");
            var refs = Git(root, "show-ref");
            var mainHead = Git(root, "symbolic-ref", "HEAD");
            var linkedHead = Git(linked, "symbolic-ref", "HEAD");
            store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            const string projectId = "branch-occupancy";
            store.WriteSetting("project.location:" + projectId, root);
            var mainThread = store.CreateThread(projectId, "Git fixture", "Main", Selection);
            var linkedThread = store.CreateThread(projectId, "Git fixture", "Linked", Selection);
            var previousThread = store.CreateThread(projectId, "Git fixture", "Existing B", Selection);
            var otherThread = store.CreateThread(projectId, "Git fixture", "Another", Selection);
            var bound = new ThreadUiState(false, false, false, null, true, null, "previous", previous);
            store.WriteThreadUiStates([
                new(linkedThread.ThreadId, new(false, false, false, null, true, null, "feature/linked", linked)),
                new(previousThread.ThreadId, bound)]);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);

            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = mainThread, IsThreadDetailsOpen = true };
            var details = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 450, Height = 730, Content = details };
            window.Show();
            window.Activate();
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)picker.Flyout!;
            var content = (StackPanel)flyout.Content!;

            Open("main");
            AssertRows(owned: "main", occupied: "feature/linked");
            Require(Status("main") is "已在此会话检出" or "Checked out in this thread",
                "the native local branch picker labels the active checkout and other worktree occupancy");
            ButtonFor("feature/linked")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(100);
            Require(flyout.IsOpen && vm.DetailsBranchName == "main",
                "disabled occupied branch does not route a switch or dismiss the picker");
            flyout.Hide();
            vm.ActiveThread = linkedThread;
            Open("feature/linked");
            AssertRows(owned: "feature/linked", occupied: "main");
            Require(Git(root, "symbolic-ref", "HEAD") == mainHead && Git(linked, "symbolic-ref", "HEAD") == linkedHead &&
                Git(root, "show-ref") == refs && !File.Exists(Path.Combine(root, ".git", "FETCH_HEAD")),
                "opening the picker and rejecting an occupied branch does not switch, rewrite refs or fetch");

            // BranchToolbar.logic.test.ts:269: a cached claim only survives when the
            // original ref is still checked out there, not merely listed there.
            Require(!Actions().Any(b => b.DataContext is "main" or "feature/available"),
                "a project thread without an explicit worktree binding is not a reuse offer");
            var action = PreviousAction();
            Git(previous, "switch", "-q", "alternate");
            Require(Git(previous, "branch", "--format=%(refname:short)", "--list", "previous") == "previous",
                "the previous ref is still listed in worktree-b");
            Press(action);
            Refused("stale picker cannot navigate to the wrong live branch");
            Require(Git(previous, "symbolic-ref", "HEAD") == "refs/heads/alternate",
                "navigation never checks out the old branch to repair stale evidence");
            Git(previous, "switch", "-q", "previous");

            Open("feature/linked");
            action = PreviousAction();
            peer.WriteThreadUiStates([new(otherThread.ThreadId, bound)]);
            Press(action);
            Refused("a second persisted binding appearing outside the view prevents ambiguous navigation");
            peer.WriteThreadUiStates([new(otherThread.ThreadId, bound with { Branch = null, WorktreePath = null })]);

            Open("feature/linked");
            action = PreviousAction();
            peer.WriteThreadUiStates([new(previousThread.ThreadId, bound with { IsArchived = true })]);
            Press(action);
            Refused("an archived destination cannot be opened from an old menu");
            peer.WriteThreadUiStates([new(previousThread.ThreadId, bound)]);

            Open("feature/linked");
            action = PreviousAction();
            // Hold every picker permit until a later navigation has cancelled
            // this pending click. No sleep or filesystem timing assumptions.
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
            {
                var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var held = 0;
                var blockers = Enumerable.Range(0, 8).Select(_ => GitDetailsReadLane.Picker.RunAsync(async ct =>
                {
                    Interlocked.Increment(ref held);
                    return await release.Task.WaitAsync(ct);
                }, deadline.Token)).ToArray();
                try
                {
                    Wait(() => Volatile.Read(ref held) == blockers.Length, "picker observations are paused");
                    var request = typeof(MainWindowViewModel).GetField("_threadSelectionRequest",
                        BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var before = (int)request.GetValue(vm)!;
                    Press(action);
                    Require(!action.IsEnabled && (int)request.GetValue(vm)! == before + 1,
                        "navigation reserves its intent before waiting on the live worktree observation");
                    vm.SelectThreadCommand.Execute(linkedThread);
                }
                finally { release.TrySetResult(true); }
                Wait(() => blockers.All(t => t.IsCompletedSuccessfully) && action.IsEnabled,
                    "superseded worktree navigation settles");
                Require(vm.ActiveThread?.ThreadId == linkedThread.ThreadId, "later intent wins over a pending worktree click");
            }
            flyout.Hide();
            Wait(() => !flyout.IsOpen, "close superseded picker");
            Open("feature/linked");
            Press(PreviousAction());
            Wait(() => !flyout.IsOpen && vm.ActiveThread?.ThreadId == previousThread.ThreadId &&
                vm.DetailsBranchName == "previous", "opens the exact existing conversation in the second worktree");
            Require(peer.ListThreads().Count == 4 && peer.ReadThreadUiStates()[previousThread.ThreadId].WorktreePath == previous &&
                peer.ReadThreadUiStates()[linkedThread.ThreadId].WorktreePath == linked &&
                Git(root, "symbolic-ref", "HEAD") == mainHead && Git(linked, "symbolic-ref", "HEAD") == linkedHead &&
                Git(previous, "symbolic-ref", "HEAD") == "refs/heads/previous" && Git(root, "show-ref") == refs &&
                File.ReadAllText(Path.Combine(previous, "keep.txt")) == "uncommitted" &&
                !File.Exists(Path.Combine(root, ".git", "FETCH_HEAD")),
                "navigation creates no thread, changes no bindings, refs or worktree content and never fetches");

            Console.WriteLine("Worktree thread: stale ref, duplicate and archived bindings refused; existing previous opened without checkout.");

            IEnumerable<Button> Actions() => content.GetVisualDescendants().OfType<Button>().Where(b =>
                b.Name == "OpenDetailsWorktreeThread" && b.IsEffectivelyVisible);
            Button PreviousAction()
            {
                var search = content.GetVisualDescendants().OfType<TextBox>().Single();
                search.Text = "previous";
                Wait(() => ButtonFor("previous") is { IsEffectivelyEnabled: false } &&
                    Actions().Any(b => b.DataContext is "previous" && b.IsEffectivelyEnabled),
                    "occupied previous has a distinct open-conversation action alongside disabled checkout");
                return Actions().Single();
            }
            static void Press(Button button)
            {
                Point point = default;
                Wait(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds is { Width: > 0, Height: > 0 } &&
                    TopLevel.GetTopLevel(button) is { } host &&
                    button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host) is { } target &&
                    host.InputHitTest(point = target) is Visual hit && (button == hit || button.IsVisualAncestorOf(hit)),
                    "the branch button owns its live pointer hit");
                var surface = TopLevel.GetTopLevel(button)!;
                surface.MouseMove(point);
                surface.MouseDown(point, MouseButton.Left);
                surface.MouseUp(point, MouseButton.Left);
                Pump(80);
            }

            void Refused(string reason)
            {
                Wait(() => vm.DetailsGitFeedback is "无法确认现有工作树的会话归属。未变更文件。" or
                    "Could not confirm a conversation for this worktree. No files were changed.", reason);
                Require(vm.ActiveThread?.ThreadId == linkedThread.ThreadId && flyout.IsOpen, reason);
                flyout.Hide();
                Wait(() => !flyout.IsOpen, "dismiss stale menu");
                vm.DetailsGitFeedback = "";
            }

            void Open(string current)
            {
                Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == current &&
                    vm.DetailsBranches.Contains("feature/available"), "the correct real Git checkout and ref list are loaded");
                flyout.ShowAt(picker);
                Wait(() => ButtonFor(current) is { IsEffectivelyVisible: true } && ButtonFor("feature/available") is not null,
                    "the native branch picker actually renders all local choices");
            }

            void AssertRows(string owned, string occupied)
            {
                Wait(() => (Status(owned) is "已在此会话检出" or "Checked out in this thread") &&
                    (Status(occupied) is "已在其他工作树检出" or "Checked out in another worktree"),
                    "occupancy identifies the selected checkout rather than assuming the main checkout is current");
                Require((Status("feature/available") is "本地分支" or "Local branch") &&
                    ButtonFor("feature/available") is { IsEffectivelyEnabled: true } &&
                    ButtonFor(owned) is { IsEffectivelyEnabled: true } &&
                    ButtonFor(occupied) is { IsEffectivelyEnabled: false },
                    "only the branch occupied by another worktree is disabled; the free and current branches remain selectable");
            }

            Button? ButtonFor(string name) => content.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(btn => btn.Content is string text && text == name && btn.IsEffectivelyVisible);
            string? Status(string name) => ButtonFor(name)?.GetVisualParent()?.GetVisualDescendants().OfType<TextBlock>()
                .SingleOrDefault(text => text.Name == "DetailsLocalBranchOccupancyLabel" && text.IsEffectivelyVisible)?.Text;
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            store?.Dispose();
            fixture.Delete(recursive: true);
        }

        static string Git(string directory, params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            foreach (var key in info.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(key);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEnd();
            var error = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "disposable worktree fixture: " + error);
            return output.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> ready, string label)
        {
            for (var i = 0; i < 160 && !ready(); i++) Pump(25);
            Require(ready(), label);
        }
    }
}
