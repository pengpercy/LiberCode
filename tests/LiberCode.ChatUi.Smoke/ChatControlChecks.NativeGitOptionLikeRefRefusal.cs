using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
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
    // Frozen GitVcsDriverCore.test.ts:6484, local refusal subset only; no
    // previous-checkout shorthand, ref RPC or upstream transport claim.
    internal static void NativeGitOptionLikeRefRefusal()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        Require(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "offline disposable local Git fixture");
        var fixture = Directory.CreateTempSubdirectory("libercode-option-like-ref-");
        var repo = fixture.CreateSubdirectory("repo").FullName;
        var worktrees = fixture.CreateSubdirectory("worktrees").FullName;
        var oldGhRepo = Environment.GetEnvironmentVariable("GH_REPO");
        MainWindowViewModel? workspace = null;
        Window? owner = null;
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, "no-hooks"));
            Git("config", "core.autocrlf", "false");
            var file = Path.Combine(repo, "README.md");
            File.WriteAllText(file, "baseline\n");
            Git("add", "--", "README.md");
            Git("commit", "-qm", "baseline");
            var head = Git("rev-parse", "HEAD");
            // Git's porcelain branch-name validator refuses -f, but its full
            // update-ref syntax can hold this literal existing ref. All refs
            // below are exclusively inside this disposable checkout.
            Git("update-ref", "refs/heads/-f", head);
            Git("switch", "-qc", "keep");
            Git("commit", "--allow-empty", "-qm", "distinct keep tip");
            var keepOid = Git("rev-parse", "HEAD");
            Git("switch", "-q", "main");
            Git("config", "branch.-f.remote", ".");
            Git("config", "branch.-f.merge", "refs/heads/keep");
            File.WriteAllText(file, "staged work\n");
            Git("add", "--", "README.md");
            File.WriteAllText(file, "uncommitted work\n");
            var index = Path.Combine(repo, ".git", "index");
            var refs = Git("for-each-ref", "--format=%(refname):%(objectname)");
            var registrations = Git("worktree", "list", "--porcelain");
            var staged = Git("ls-files", "--stage", "-z");
            Require(refs.Split('\n').Any(row => row == "refs/heads/-f:" + head) &&
                Git("config", "--get", "branch.-f.remote") == "." &&
                Git("config", "--get", "branch.-f.merge") == "refs/heads/keep" &&
                Git("show", ":README.md") == "staged work" &&
                Git("symbolic-ref", "HEAD") == "refs/heads/main" && keepOid != head && !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                "real option-like local ref exists beside ordinary keep with distinct staged/dirtied content");
            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(AddLocalProjectFixture(vm, repo) is null, "the only project is the disposable checkout");
            var details = new ThreadDetails { DataContext = vm };
            var window = owner = new Window { Width = 460, Height = 720, Content = details };
            window.Show(); window.Activate();
            Wait(() => window.IsActive && vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" &&
                vm.DetailsBranches.Contains("-f") && vm.DetailsBranches.Contains("keep"),
                "actual native Details sees literal -f and ordinary keep refs");
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)picker.Flyout!;
            var content = (StackPanel)flyout.Content!;
            Open();
            Wait(() => vm.DetailsLocalBranchOccupancy.ContainsKey("main"),
                "actual branch picker has completed local checkout observation");
            var initialIndex = File.ReadAllBytes(index);
            Require(Original("main") && initialIndex.Length > 0, "exact dirty, index and refs baseline");
            Console.WriteLine("native option-like Git ref preflight: real literal -f local branch, staged and dirty bytes, current main and ordinary keep");

            TypeQuery("-f");
            var invalid = Choice("-f");
            Require(invalid.IsEffectivelyEnabled, "actual raw -f row is rendered as a branch choice, not injected input");
            Press(invalid);
            Wait(() => !flyout.IsOpen && !string.IsNullOrWhiteSpace(vm.DetailsGitFeedback),
                "actual native branch selection refuses option-like name visibly");
            Require(vm.DetailsBranchName == "main" &&
                details.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible &&
                    label.Text == vm.DetailsGitFeedback) && Original("main") &&
                initialIndex.SequenceEqual(File.ReadAllBytes(index)),
                "native physical selection of -f cannot detach or force-switch, and raw index/ref/file bytes stay exact");

            Open();
            TypeQuery("--list");
            Require(vm.DetailsBranchSearch == "--list" && vm.DetailsNewBranchName is null && !vm.CanCreateDetailsLocalBranch &&
                !content.GetVisualDescendants().OfType<Button>().Any(button => button.Name == "CreateDetailsLocalBranchButton" &&
                    button.IsEffectivelyVisible) && Original("main") && initialIndex.SequenceEqual(File.ReadAllBytes(index)),
                "native branch creation refuses option-like user input rather than treating it as Git syntax");
            flyout.Hide(); Pump(120);

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var service = new GitWorkspaceService();
            Require(!Task.Run(() => service.CreateLocalBranchAsync(repo, "--list", "main", () => true, deadline.Token))
                    .GetAwaiter().GetResult(),
                "existing branch creation boundary rejects exact option-like name");
            var manager = new WorktreeManager();
            foreach (var request in new (string Branch, string? Base, bool Existing)[]
            {
                ("--detach", null, true), ("-M", null, true), ("-D", null, true),
                ("renamed", "-M", false), ("keep", "-D", false), ("-M", "keep", false), ("-D", "keep", false),
            })
            {
                var target = Path.Combine(worktrees, "wt");
                var result = Task.Run(() => manager.CreateWorktreeAsync(repo, request.Branch, request.Base,
                    worktrees, deadline.Token, destination: target, existingBranch: request.Existing)).GetAwaiter().GetResult();
                Require(!result.Success && !Directory.Exists(target) && !File.Exists(target) &&
                    !Directory.EnumerateFileSystemEntries(worktrees).Any() && Original("main") &&
                    initialIndex.SequenceEqual(File.ReadAllBytes(index)),
                    "existing worktree boundary refuses literal option-like branch/base without creating checkout or changing refs");
            }
            Console.WriteLine("native option-like Git refs refused: physical -f, --list creation, all seven invalid worktree requests, exact original checkout/index/refs");

            Open(); TypeQuery("keep"); Press(Choice("keep"));
            Wait(() => !flyout.IsOpen && vm.DetailsBranchName == "keep" &&
                Git("symbolic-ref", "HEAD") == "refs/heads/keep",
                "actual ordinary previously observed branch remains switchable");
            Require(Original("keep") && Git("ls-files", "--stage", "-z") == staged,
                "valid switch remains attached, exact staged content and dirty file preserved without ref mutation or transport");
            Console.WriteLine("native option-like Git ref accepted: real invalid branches cannot change local checkout, ordinary keep still switches with dirty/index contents intact");

            bool Original(string current) => Git("symbolic-ref", "HEAD") == "refs/heads/" + current &&
                Git("rev-parse", "HEAD") == (current == "main" ? head : keepOid) &&
                Git("for-each-ref", "--format=%(refname):%(objectname)") == refs &&
                Git("worktree", "list", "--porcelain") == (current == "main" ? registrations :
                    registrations.Replace("HEAD " + head, "HEAD " + keepOid, StringComparison.Ordinal)
                        .Replace("branch refs/heads/main", "branch refs/heads/keep", StringComparison.Ordinal)) &&
                Git("config", "--get", "branch.-f.remote") == "." && Git("config", "--get", "branch.-f.merge") == "refs/heads/keep" &&
                Git("ls-files", "--stage", "-z") == staged && Git("show", ":README.md") == "staged work" &&
                File.ReadAllText(file) == "uncommitted work\n" && !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")) &&
                Git("remote") == "";

            void Open()
            {
                Press(picker);
                Wait(() => flyout.IsOpen && content.IsEffectivelyVisible, "actual familiar branch dropdown opens");
            }
            void TypeQuery(string query)
            {
                var field = content.GetVisualDescendants().OfType<TextBox>().Single();
                Press(field);
                Require(field.IsFocused, "actual branch search field owns focus");
                var top = TopLevel.GetTopLevel(field)!;
                top.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                top.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                top.KeyTextInput(query);
                Wait(() => vm.DetailsBranchSearch == query, "physical native query preserves exact option spelling");
            }
            Button Choice(string name)
            {
                Button? button = null;
                Wait(() => (button = content.GetVisualDescendants().OfType<Button>().SingleOrDefault(candidate =>
                    candidate.IsEffectivelyVisible && candidate.Content is string text && text == name)) is not null,
                    "exact visible real local ref " + name);
                return button!;
            }
        }
        finally
        {
            owner?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("GH_REPO", oldGhRepo);
            fixture.Delete(recursive: true);
        }

        static void Press(Control control)
        {
            Point point = default;
            Wait(() => control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Bounds is { Width: > 0, Height: > 0 } &&
                TopLevel.GetTopLevel(control) is { } host &&
                control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), host) is { } target &&
                host.InputHitTest(point = target) is Visual hit && (control == hit || control.IsVisualAncestorOf(hit)),
                "actual mounted branch control owns pointer hit");
            var surface = TopLevel.GetTopLevel(control)!;
            surface.MouseMove(point); surface.MouseDown(point, MouseButton.Left); surface.MouseUp(point, MouseButton.Left); Pump(100);
        }
        string Git(params string[] args)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var command = new ProcessStartInfo("git") { WorkingDirectory = repo };
            foreach (var key in command.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                command.Environment.Remove(key);
            command.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            command.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            command.Environment["GIT_ALLOW_PROTOCOL"] = "";
            command.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            foreach (var arg in args) command.ArgumentList.Add(arg);
            var result = Task.Run(() => ProjectMachine.RunProcessAsync(command, null, limit.Token)).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
        static void Wait(Func<bool> ready, string message)
        {
            var timer = Stopwatch.StartNew();
            while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(ready(), message);
        }
    }
}
