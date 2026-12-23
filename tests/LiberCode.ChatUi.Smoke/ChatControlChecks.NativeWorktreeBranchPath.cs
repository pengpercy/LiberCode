using System.Diagnostics;
using System.Reflection;
using Avalonia;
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
    internal static void NativeWorktreeBranchPath()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-native-worktree-path-");
        var root = fixture.CreateSubdirectory("main").FullName;
        var linked = Path.Combine(fixture.FullName, "linked checkout");
        var moved = Path.Combine(fixture.FullName, "moved checkout");
        const string branch = "feature/available";
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git(root, "init", "-qb", "main");
            Git(root, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "--allow-empty", "-qm", "base");
            Git(root, "branch", branch);
            var refs = Git(root, "show-ref");
            var head = Git(root, "symbolic-ref", "HEAD");
            store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            const string project = "worktree-path-fixture";
            store.WriteSetting("project.location:" + project, root);
            var thread = store.CreateThread(project, "Git fixture", "Main", Selection);
            var binding = new ThreadUiState(false, false, false, null, true, null, "main", null);
            store.WriteThreadUiStates([new(thread.ThreadId, binding)]);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = thread, IsThreadDetailsOpen = true };
            var details = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 560, Height = 730, Content = details };
            window.Show();
            window.Activate();
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)picker.Flyout!;
            var content = (StackPanel)flyout.Content!;

            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" &&
                vm.DetailsBranches.Contains(branch), "the real local Git refs have loaded");
            Open(DetailsBranchOccupancy.Local);
            var before = PathText();
            Close();

            Git(root, "worktree", "add", "-q", "--", linked, branch);
            Require(Git(linked, "symbolic-ref", "HEAD") == "refs/heads/" + branch &&
                Git(linked, "rev-parse", "--show-toplevel") == linked, "real linked checkout registered");
            Open(DetailsBranchOccupancy.OtherCheckout);
            var afterAdd = PathText();
            Close();

            Git(root, "worktree", "move", "--", linked, moved);
            Require(!Directory.Exists(linked) && Git(moved, "symbolic-ref", "HEAD") == "refs/heads/" + branch &&
                Git(moved, "rev-parse", "--show-toplevel") == moved, "real linked checkout moved");
            Open(DetailsBranchOccupancy.OtherCheckout);
            var afterMove = PathText();
            Close();

            Git(root, "worktree", "remove", "--", moved);
            Require(!Directory.Exists(moved) && Git(root, "worktree", "list", "--porcelain")
                .Split('\n').Count(line => line.StartsWith("worktree ", StringComparison.Ordinal)) == 1,
                "real linked checkout removed without force");
            Open(DetailsBranchOccupancy.Local);
            var afterRemove = PathText();
            Close();
            Require(Git(root, "show-ref") == refs && Git(root, "symbolic-ref", "HEAD") == head &&
                Git(root, "status", "--porcelain") == "" && Git(root, "remote") == "" &&
                !File.Exists(Path.Combine(root, ".git", "FETCH_HEAD")) && store.ListThreads().Count == 1 &&
                store.ReadThreadUiStates()[thread.ThreadId] == binding &&
                vm.ActiveThread?.ThreadId == thread.ThreadId,
                "passive branch observations do not change refs, repository, thread binding or fetch");
            Console.WriteLine("native worktree path preflight: real mounted picker observed free, linked, moved and removed; no navigation offer, binding or refs changed");
            if (before is null && afterAdd is null && afterMove is null && afterRemove is null)
                Console.WriteLine("native worktree path old outcome: occupancy updates but the passive registered checkout path is never rendered");
            Require(before is null && afterAdd == linked && afterMove == moved && afterRemove is null,
                "native worktree path red: the occupied local branch must show its exact registered checkout path and clear stale paths after move or removal");
            // Deliberately create conflicting registrations only in this disposable
            // repository. No ambiguous location should become display evidence.
            Git(root, "worktree", "add", "-q", "--", linked, branch);
            Git(root, "worktree", "add", "--force", "-q", "--", moved, branch);
            Require(Git(linked, "symbolic-ref", "HEAD") == "refs/heads/" + branch &&
                Git(moved, "symbolic-ref", "HEAD") == "refs/heads/" + branch,
                "two live registrations really occupy the same branch");
            Open(DetailsBranchOccupancy.OtherCheckout);
            Require(PathText() is null, "ambiguous branch retains occupancy but publishes no path");
            Close();
            Git(root, "worktree", "remove", "--", moved);
            Open(DetailsBranchOccupancy.OtherCheckout);
            Require(PathText() == linked, "a unique verified registration becomes displayable again");
            Close();
            Git(root, "worktree", "remove", "--", linked);

            // A bidi override is an actual local path character, not display authority.
            foreach (var hidden in new[] { "\u202E", "\U000E0001", "\U000E007F" })
            {
                var misleading = Path.Combine(fixture.FullName, "checkout-" + hidden + "name");
                Git(root, "worktree", "add", "-q", "--", misleading, branch);
                Require(Directory.Exists(misleading) && Git(misleading, "symbolic-ref", "HEAD") == "refs/heads/" + branch,
                    "the BMP or supplementary format-character path is an actual registered checkout");
                Open(DetailsBranchOccupancy.OtherCheckout);
                Require(PathText() is null, "format-character path retains occupancy but is not rendered");
                Close();
                Git(root, "worktree", "remove", "--", misleading);
            }
            // A valid supplementary scalar is not an unmatched surrogate.
            var ordinaryUnicode = Path.Combine(fixture.FullName, "checkout-\U0001F642name");
            Git(root, "worktree", "add", "-q", "--", ordinaryUnicode, branch);
            Require(Directory.Exists(ordinaryUnicode) &&
                Git(ordinaryUnicode, "symbolic-ref", "HEAD") == "refs/heads/" + branch,
                "ordinary supplementary path is an actual registered checkout");
            Open(DetailsBranchOccupancy.OtherCheckout);
            Require(PathText() == ordinaryUnicode, "ordinary supplementary scalar remains exact");
            Close();
            Git(root, "worktree", "remove", "--", ordinaryUnicode);
            Open(DetailsBranchOccupancy.Local);
            Require(PathText() is null, "the free branch never shows any stale location");
            Close();
            Require(Git(root, "show-ref") == refs && Git(root, "symbolic-ref", "HEAD") == head &&
                Git(root, "status", "--porcelain") == "" && Git(root, "remote") == "" &&
                !File.Exists(Path.Combine(root, ".git", "FETCH_HEAD")) && store.ListThreads().Count == 1 &&
                store.ReadThreadUiStates()[thread.ThreadId] == binding && vm.ActiveThread?.ThreadId == thread.ThreadId,
                "negative observations do not change refs, repository, thread binding or fetch");
            Console.WriteLine("native worktree path negatives: duplicate, BMP and supplementary format locations omitted; ordinary supplementary path preserved; occupancy, binding and refs unchanged");
            Console.WriteLine("native worktree path accepted: exact passive path follows the registered checkout and clears on removal");

            void Open(DetailsBranchOccupancy expected)
            {
                Point point = default;
                Wait(() => picker.IsEffectivelyVisible && picker.IsEffectivelyEnabled &&
                    picker.Bounds is { Width: > 0, Height: > 0 } &&
                    picker.TranslatePoint(new Point(picker.Bounds.Width / 2, picker.Bounds.Height / 2), window) is { } target &&
                    window.InputHitTest(point = target) is Visual hit && (picker == hit || picker.IsVisualAncestorOf(hit)),
                    "the branch picker owns its physical hit target");
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Wait(() => flyout.IsOpen && vm.DetailsLocalBranchOccupancy.ContainsKey("main") &&
                    vm.DetailsLocalBranchOccupancy.GetValueOrDefault(branch) == expected &&
                    BranchRow() is { } row && row.IsEffectivelyEnabled == (expected == DetailsBranchOccupancy.Local),
                    "fresh actual branch occupancy appears in mounted picker");
                Require(Status() == (expected == DetailsBranchOccupancy.Local ? "Local branch" : "Checked out in another worktree") ||
                    Status() == (expected == DetailsBranchOccupancy.Local ? "本地分支" : "已在其他工作树检出"),
                    "existing branch status remains unchanged");
                Require(!content.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.Name == "OpenDetailsWorktreeThread" && button.DataContext is string name &&
                    name == branch && button.IsEffectivelyVisible), "unowned checkout has no open-conversation action");
            }

            void Close()
            {
                flyout.Hide();
                Wait(() => !flyout.IsOpen, "branch picker closed");
            }

            Button? BranchRow() => content.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.Content is string name && name == branch && button.IsEffectivelyVisible);
            string? Status() => BranchRow()?.GetVisualParent()?.GetVisualDescendants().OfType<TextBlock>()
                .SingleOrDefault(text => text.Name == "DetailsLocalBranchOccupancyLabel" && text.IsEffectivelyVisible)?.Text;
            string? PathText() => BranchRow()?.GetVisualParent()?.GetVisualDescendants().OfType<TextBlock>()
                .SingleOrDefault(text => text.Name == "DetailsLocalBranchWorktreePath" && text.IsEffectivelyVisible)?.Text;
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
            info.Environment["GIT_NO_LAZY_FETCH"] = "1";
            info.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var child = Process.Start(info)!;
            var stdout = child.StandardOutput.ReadToEnd();
            var stderr = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "disposable worktree fixture: " + stderr);
            return stdout.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> ready, string label)
        {
            for (var i = 0; i < 200 && !ready(); i++) Pump(25);
            Require(ready(), label);
        }
    }
}
