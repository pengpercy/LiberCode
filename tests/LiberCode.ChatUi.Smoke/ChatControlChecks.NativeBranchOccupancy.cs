using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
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
            var refs = Git(root, "show-ref");
            var mainHead = Git(root, "symbolic-ref", "HEAD");
            var linkedHead = Git(linked, "symbolic-ref", "HEAD");
            store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            const string projectId = "branch-occupancy";
            store.WriteSetting("project.location:" + projectId, root);
            var mainThread = store.CreateThread(projectId, "Git fixture", "Main", Selection);
            var linkedThread = store.CreateThread(projectId, "Git fixture", "Linked", Selection);
            store.WriteThreadUiStates([new(linkedThread.ThreadId, new(false, false, false, null, true, null, "feature/linked", linked))]);

            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = mainThread, IsThreadDetailsOpen = true };
            var details = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 450, Height = 730, Content = details };
            window.Show();
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)picker.Flyout!;
            var content = (StackPanel)flyout.Content!;

            Open("main");
            Require(Status("main") is "已在此会话检出" or "Checked out in this thread",
                "the native local branch picker labels the active checkout and other worktree occupancy");
            AssertRows(owned: "main", occupied: "feature/linked");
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

            void Open(string current)
            {
                Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == current &&
                    vm.DetailsBranches.Contains("feature/available"), "the correct real Git checkout and ref list are loaded");
                flyout.ShowAt(picker);
                Wait(() => ButtonFor(current) is { IsEffectivelyVisible: true } && ButtonFor("feature/available") is not null,
                    "the native branch picker actually renders all local choices");
                Pump(280);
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
