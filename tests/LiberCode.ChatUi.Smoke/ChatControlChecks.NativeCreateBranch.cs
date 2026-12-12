using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCreateBranch()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-native-create-branch-");
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, ".git", "no-hooks"));
            var tracked = Path.Combine(fixture.FullName, "README.md");
            File.WriteAllText(tracked, "base\n");
            Git("add", "--", "README.md");
            Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD").Output;
            File.AppendAllText(tracked, "uncommitted\n");
            var index = File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"));

            vm = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, fixture.FullName) is null, "the disposable checkout is selected");
            var details = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 445, Height = 720, Content = details };
            window.Show();
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" && vm.DetailsBranches.Contains("main"),
                "the actual Details panel sees the local checkout and current branch");
            var trigger = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)trigger.Flyout!;
            var content = (StackPanel)flyout.Content!;
            flyout.ShowAt(trigger);
            Pump(100);
            var search = content.GetVisualDescendants().OfType<TextBox>().Single();
            Require(search.Focus(), "native branch input has focus");
            window.KeyTextInput("new   branch");
            Wait(() => vm.DetailsBranchSearch == "new   branch", "the branch picker received the exact typed whitespace");
            var offered = FindCreate();
            Require(offered is { IsEffectivelyVisible: true },
                "the native branch picker offers explicit creation with its normalized branch name");
            var create = offered!;
            Require(create.Content is string name && name.Contains("new-branch", StringComparison.Ordinal) &&
                Git("show-ref", "--verify", "--quiet", "--", "refs/heads/new-branch").Exit != 0,
                "typing explains the exact new name but does not write any Git ref");
            create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => vm.DetailsBranches.Contains("new-branch") &&
                Git("show-ref", "--verify", "--hash", "--", "refs/heads/new-branch").Output == head,
                "one explicit click creates the exact new branch at the checked-out commit");
            Require(ReferenceEquals(create, FindCreate()) && !create.IsEffectivelyVisible && vm.DetailsBranchName == "main",
                "the existing normalized branch cannot be created a second time and no checkout switch occurs");
            search.Text = "bad..branch";
            Pump(75);
            Require(FindCreate() is not { IsEffectivelyVisible: true } &&
                Git("show-ref", "--verify", "--quiet", "--", "refs/heads/bad..branch").Exit != 0,
                "an invalid Git branch name offers no creation");
            Require(Git("symbolic-ref", "HEAD").Output == "refs/heads/main" &&
                Git("rev-parse", "HEAD").Output == head && File.ReadAllText(tracked) == "base\nuncommitted\n" &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                !File.Exists(Path.Combine(fixture.FullName, ".git", "FETCH_HEAD")),
                "local ref creation alone leaves HEAD, index and dirty file bytes unchanged and never fetches");

            Button? FindCreate() => content.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.Name == "CreateDetailsLocalBranchButton");
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
            fixture.Delete(recursive: true);
        }

        (int Exit, string Output) Git(params string[] args)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = fixture.FullName, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_NO_LAZY_FETCH"] = "1";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (args[0] != "show-ref") Require(process.ExitCode == 0, "disposable Git fixture: " + error);
            return (process.ExitCode, output.TrimEnd('\r', '\n'));
        }

        static void Wait(Func<bool> ready, string description)
        {
            for (var tick = 0; tick < 180 && !ready(); tick++) Pump(25);
            Require(ready(), description);
        }
    }
}
