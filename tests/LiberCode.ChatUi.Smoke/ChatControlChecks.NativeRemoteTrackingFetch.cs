using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeRemoteTrackingFetch()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/git") || !File.Exists("/bin/sh")) return;
        var fixture = Directory.CreateTempSubdirectory("libercode-native-fetch-tracking-");
        var root = fixture.FullName;
        var checkout = Path.Combine(root, "checkout");
        var linked = Path.Combine(root, "linked");
        var remote = Path.Combine(root, "remote");
        var maker = Path.Combine(root, "maker");
        var bin = fixture.CreateSubdirectory("bin").FullName;
        var log = Path.Combine(root, "commands");
        var environment = new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_OPTIONAL_LOCKS"] = "0",
            ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_TERMINAL_PROMPT"] = "0" };
        const string witness = "LIBERCODE_FIXTURE_REMOTE_TRACKING_LOG";
        var previousPath = Environment.GetEnvironmentVariable("PATH");
        var previousWitness = Environment.GetEnvironmentVariable(witness);
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git(root, "init", "--bare", "-qb", "main", remote);
            Git(root, "init", "-qb", "main", maker);
            File.WriteAllText(Path.Combine(maker, "readme.txt"), "original\n");
            Git(maker, "add", "--", "readme.txt");
            Commit("initial");
            Git(maker, "remote", "add", "origin", remote);
            Git(maker, "push", "-q", "origin", "main");
            Git(root, "clone", "-q", "--", remote, checkout);
            Git(checkout, "worktree", "add", "-qb", "feature", linked);
            var primaryHead = Git(checkout, "rev-parse", "HEAD");
            var linkedHead = Git(linked, "rev-parse", "HEAD");
            var index = Git(checkout, "rev-parse", "--path-format=absolute", "--git-path", "index");
            var linkedIndex = Git(linked, "rev-parse", "--path-format=absolute", "--git-path", "index");
            var indexBytes = File.ReadAllBytes(index);
            var linkedBytes = File.ReadAllBytes(linkedIndex);
            Require(Git(checkout, "rev-parse", "--path-format=absolute", "--git-common-dir") ==
                Git(linked, "rev-parse", "--path-format=absolute", "--git-common-dir"), "the two real checkouts share only their repository refs");
            File.WriteAllText(Path.Combine(maker, "remote.txt"), "remote only\n");
            Git(maker, "add", "--", "remote.txt");
            Commit("remote advance");
            Git(maker, "push", "-q", "origin", "main", "main:review-target");

            var shim = Path.Combine(bin, "git");
            File.WriteAllText(shim, """
                #!/bin/sh
                for arg in "$@"; do
                    case "$arg" in
                        fetch|pull|merge|rebase) printf '%s\0' "$arg" >> "$LIBERCODE_FIXTURE_REMOTE_TRACKING_LOG"; break ;;
                    esac
                done
                export GIT_ALLOW_PROTOCOL=file GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1 GIT_OPTIONAL_LOCKS=0
                exec /usr/bin/git "$@"
                """ + Environment.NewLine);
            File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + previousPath);
            Environment.SetEnvironmentVariable(witness, log);
            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, checkout) is null, "the real target checkout was admitted");
            var details = new ThreadDetails { DataContext = vm };
            var changes = new RightPanelTabs { DataContext = vm };
            var split = new Grid { ColumnDefinitions = new ColumnDefinitions("320,*") };
            Grid.SetColumn(changes, 1);
            split.Children.Add(details);
            split.Children.Add(changes);
            window = new Window { Width = 1160, Height = 780, Content = split };
            window.Show();
            vm.IsThreadDetailsOpen = true;
            vm.RefreshThreadDetails();

            var label = details.FindControl<TextBlock>("ThreadDetailsTrackingStatus")!;
            Await(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main", "details settled on the real main checkout");
            Require(!label.IsEffectivelyVisible && Git(checkout, "rev-list", "--count", "HEAD..@{upstream}") == "0" &&
                !File.Exists(log), "passive details read stable cached tracking without contacting the remote");
            var gitActions = details.FindControl<Button>("GitActionsDropdownButton")!;
            Click(window, gitActions);
            var flyout = (Flyout)gitActions.Flyout!;
            Await(() => flyout.IsOpen, "the real Git actions menu is open");
            var fetch = ((StackPanel)flyout.Content!).Children.OfType<Button>()
                .SingleOrDefault(button => button.Name == "DetailsFetchTrackingButton");
            Require(fetch is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "native Git actions offer a separate explicit Fetch without pulling");
            var action = fetch!;
            var host = TopLevel.GetTopLevel(action)!;
            var pointer = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), host)!.Value;
            host.MouseMove(pointer);
            host.MouseDown(pointer, MouseButton.Left);
            host.MouseUp(pointer, MouseButton.Left);
            Await(() => label.IsEffectivelyVisible &&
                label.Text is "本地上游记录：↑0 ↓1" or "Local tracking info: ↑0 ↓1", "the real Fetch button refreshes remote divergence");
            Require(ReadCommands().SequenceEqual(["fetch"]) && Git(checkout, "rev-list", "--count", "HEAD..@{upstream}") == "1",
                "exactly one actual Git fetch took place and no pull or merge ran");
            Require(AddLocalProjectFixture(vm, linked) is null, "the linked checkout was selected without fetching");
            vm.RefreshThreadDetails();
            Await(() => vm.DraftProject?.Location == linked && vm.DetailsBranchName == "feature", "details switched to the correct linked branch");
            var showDiff = details.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                button.Command == vm.SelectInspectorTabCommand && Equals(button.CommandParameter, "Diff"));
            Click(window, showDiff);
            var compare = changes.FindControl<Button>("DiffCompareTargetButton")!;
            Await(() => vm.IsDiffTab && compare.IsEffectivelyVisible, "the native Changes compare picker is mounted for the linked checkout");
            Click(window, compare);
            var bases = (Flyout)compare.Flyout!;
            Await(() => bases.IsOpen, "the real Changes base menu is open");
            var panel = (StackPanel)bases.Content!;
            var search = panel.Children.OfType<TextBox>().Single();
            var items = (ItemsControl)panel.Children.OfType<ScrollViewer>().Single().Content!;
            Await(() => items.Items.Count > 0 && search.IsEffectivelyVisible, "the linked picker read its freshly available refs");
            search.Focus();
            TopLevel.GetTopLevel(search)!.KeyTextInput("review-target");
            Await(() => items.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                button.DataContext is GitDiffBaseReference { FullName: "refs/remotes/origin/review-target", Label: "origin/review-target" }),
                "native linked Changes picks the new shared remote tracking ref without a second fetch");
            bases.Hide();
            Require(ReadCommands().SequenceEqual(["fetch"]) &&
                Git(checkout, "rev-parse", "HEAD") == primaryHead && Git(linked, "rev-parse", "HEAD") == linkedHead &&
                File.ReadAllBytes(index).SequenceEqual(indexBytes) && File.ReadAllBytes(linkedIndex).SequenceEqual(linkedBytes) &&
                !File.Exists(Path.Combine(checkout, "remote.txt")) && !File.Exists(Path.Combine(linked, "remote.txt")),
                "both original branches, index bytes and working copies are unchanged");
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("PATH", previousPath);
            Environment.SetEnvironmentVariable(witness, previousWitness);
            fixture.Delete(recursive: true);
        }

        string[] ReadCommands() => File.Exists(log) ? File.ReadAllText(log).Split('\0', StringSplitOptions.RemoveEmptyEntries) : [];
        void Commit(string message) => Git(maker, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgsign=false", "commit", "-qm", message);
        string Git(string directory, params string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var operation = Task.Run(() => ProjectMachine.Local.RunAsync(directory, "/usr/bin/git", args, timeout.Token, environment: environment));
            Await(() => operation.IsCompleted, "the disposable local Git command returned");
            var value = operation.GetAwaiter().GetResult();
            Require(value.ExitCode == 0, "the fixture uses only a temporary local Git path");
            return value.StdOut.TrimEnd('\r', '\n');
        }
        static void Await(Func<bool> predicate, string explanation)
        {
            var clock = Stopwatch.StartNew();
            while (!predicate() && clock.ElapsedMilliseconds < 7500) Pump(15);
            Require(predicate(), explanation);
        }
    }
}
