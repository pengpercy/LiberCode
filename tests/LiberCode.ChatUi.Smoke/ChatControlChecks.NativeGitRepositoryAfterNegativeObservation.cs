using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen VcsDriverRegistry.test.ts:69: one old-negative directory becomes
    // a real local repository. This exercises native on-demand observation,
    // not upstream registry caching, requestedKind or automatic watching.
    internal static void NativeGitRepositoryAfterNegativeObservation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "negative-repo-observation-fixture";
        const string peerProject = "negative-repo-observation-peer";
        const string draft = "Keep exact original draft\nwith a second line";
        const string peerDraft = "Keep independent peer draft";
        const string original = "original local project text\n";
        const string changed = "original local project text\nexternal local edit\n";
        Require(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "isolated native local Git observation fixture");
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("project").FullName;
        var peer = fixture.Root.CreateSubdirectory("peer").FullName;
        var template = fixture.Root.CreateSubdirectory("empty-template").FullName;
        var hooks = fixture.Root.CreateSubdirectory("empty-hooks").FullName;
        var file = Path.Combine(repo, "README.md");
        var peerFile = Path.Combine(peer, "README.md");
        File.WriteAllText(file, original);
        File.WriteAllText(peerFile, "independent non-repository text\n");
        var savedGhRepo = Environment.GetEnvironmentVariable("GH_REPO");
        Environment.SetEnvironmentVariable("GH_REPO", null);
        var path = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(path);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, repo);
        store.WriteSetting("project.location:" + peerProject, peer);
        var own = store.CreateThread(project, "Fixture", "Original local project", Selection);
        var other = store.CreateThread(peerProject, "Fixture", "Independent non-repository", Selection);
        store.WriteComposerDraft(own.ThreadId, draft);
        store.WriteComposerDraft(other.ThreadId, peerDraft);
        MainWindowViewModel? workspace = null;
        MainWindow? window = null;
        try
        {
            var vm = workspace = new MainWindowViewModel(store)
            {
                ActiveThread = store.GetThread(own.ThreadId), IsRightPanelOpen = false, IsThreadDetailsOpen = false,
                IsTerminalOpen = false, IsSidebarOpen = true
            };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            if (!vm.Projects.Any(item => item.Id == project))
                vm.Projects.Add(new ProjectOption(project, "Original local project", "Local", repo));
            if (!vm.Projects.Any(item => item.Id == peerProject))
                vm.Projects.Add(new ProjectOption(peerProject, "Independent peer", "Local", peer));
            var service = (GitWorkspaceService)typeof(MainWindowViewModel).GetField("_gitWorkspace", hidden)!.GetValue(vm)!;
            var request = typeof(MainWindowViewModel).GetMethod("RequestThreadDetailsRefreshAsync", hidden)!;
            var projectProperty = typeof(MainWindowViewModel).GetProperty("CurrentProject", hidden)!;
            var directoryProperty = typeof(MainWindowViewModel).GetProperty("InspectorWorkingDirectory", hidden)!;
            string? CurrentProjectId() => (projectProperty.GetValue(vm) as ProjectOption)?.Id;
            string? CurrentDirectory() => directoryProperty.GetValue(vm) as string;
            window = new MainWindow { Width = 1440, Height = 840, DataContext = vm };
            var toolbar = window.FindControl<Button>("ClosedPanelDetailsButton")!;
            var pane = window.FindControl<Border>("DetailsPane")!;
            var details = (ThreadDetails)pane.Child!;
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            var composer = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            window.Show(); window.Activate();
            Wait(() => window.IsActive && !pane.IsEffectivelyVisible && vm.ActiveThread?.ThreadId == own.ThreadId &&
                CurrentProjectId() == project && CurrentDirectory() == repo && composer.Text == draft,
                "actual native workspace owns the original ordinary non-repository directory and draft");
            Require(!Directory.Exists(Path.Combine(repo, ".git")) && !Directory.Exists(Path.Combine(peer, ".git")) &&
                ProbeRoot(repo) is null && ProbeBranch(repo) is null && ProbeRoot(peer) is null && ProbeBranch(peer) is null,
                "the same real Git service initially sees no repository in either exact directory");
            Open();
            // Await the existing local refresh receipt; do not establish an
            // initial negative merely by observing the default false value.
            CompleteRead();
            Require(pane.IsEffectivelyVisible && !vm.IsDetailsGitAvailable && !picker.IsEffectivelyVisible &&
                vm.DetailsBranches.Count == 0 && vm.DetailsBranchName == "" && OriginalOwner() && Durable(),
                "completed actual native read shows no Git actions for the original directory");
            Console.WriteLine("native repository-after-negative preflight: same real service negative in exact original directory and peer; mounted Details completed no-Git observation, draft and files intact");
            Close();

            // Only this disposable fixture receives git metadata. At the new
            // unborn checkpoint root and branch are already observable, even
            // before the explicit commit used to populate the git details.
            Git("init", "-qb", "fixture-main", "--template=" + template);
            Git("config", "core.hooksPath", hooks);
            Git("config", "core.autocrlf", "false");
            Require(ProbeRoot(repo) == repo && ProbeBranch(repo) == "fixture-main" && ProbeRoot(peer) is null &&
                File.ReadAllText(file) == original && Durable(),
                "same original negative service now finds exact real newly initialized unborn checkout");
            Git("add", "--", "README.md");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                "commit", "-qm", "fixture base");
            File.WriteAllText(file, changed);
            var head = Git("rev-parse", "HEAD");
            var index = Path.Combine(repo, ".git", "index");
            var indexBefore = File.ReadAllBytes(index);
            var refs = Git("for-each-ref", "--format=%(refname):%(objectname)");
            Require(head.Length == 40 && refs == "refs/heads/fixture-main:" + head && indexBefore.Length > 0 &&
                ProbeRoot(repo) == repo && ProbeBranch(repo) == "fixture-main" && OriginalOwner(),
                "real new checkout has one committed ref and same original active owner");
            Open();
            // No explicit refresh or VM assignment here: physical Details
            // entry itself must show the newly-created repository.
            Wait(() => pane.IsEffectivelyVisible && picker.IsEffectivelyVisible && vm.IsDetailsGitAvailable &&
                vm.DetailsBranchName == "fixture-main" && vm.DetailsBranches.SequenceEqual(new[] { "fixture-main" }) &&
                vm.DetailsAddedLabel == "+1" && vm.DetailsRemovedLabel == "-0" && ActualBranchAndCounts(), "physical Details reopen exposes real newly-created local branch and changed line count");
            Require(OriginalOwner() && Durable() && CheckoutUntouched(),
                "same active thread draft, exact worktree and independent unopened peer remain unchanged after re-observation");
            Console.WriteLine("native repository-after-negative repository: physical reopen displays exact newly-created branch and real dirty summary, no stale negative");
            Close();
            vm.ActiveThread = store.GetThread(other.ThreadId);
            Wait(() => vm.ActiveThread?.ThreadId == other.ThreadId && CurrentProjectId() == peerProject &&
                CurrentDirectory() == peer && composer.Text == peerDraft, "peer owns its original separate directory and draft");
            Open(); CompleteRead();
            Require(pane.IsEffectivelyVisible && !picker.IsEffectivelyVisible && !vm.IsDetailsGitAvailable &&
                vm.DetailsBranches.Count == 0 && ProbeRoot(peer) is null && ProbeBranch(peer) is null && Durable() && CheckoutUntouched(),
                "independent still-negative peer never inherits the discovered repository");
            Close();
            vm.ActiveThread = store.GetThread(own.ThreadId);
            Wait(OriginalOwner, "the original local conversation is restored");
            Open();
            Wait(() => picker.IsEffectivelyVisible && vm.IsDetailsGitAvailable && vm.DetailsBranchName == "fixture-main" &&
                vm.DetailsAddedLabel == "+1" && ActualBranchAndCounts(), "physical original owner return still displays its actual checkout");
            Require(OriginalOwner() && Durable() && CheckoutUntouched() && ProbeRoot(repo) == repo && ProbeRoot(peer) is null,
                "native local re-observation leaves exactly both drafts, zero turns/queue, source and Git state intact");
            Console.WriteLine("native repository-after-negative accepted: same path negative then real init and physical Details observation, exact dirty summary, independent non-repo peer and drafts intact");

            bool ActualBranchAndCounts() => picker.GetVisualDescendants().OfType<BranchPathLabel>().Any(label =>
                label.IsEffectivelyVisible && label.FullText == "fixture-main" && label.Text == "fixture-main") &&
                details.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                    Equals(button.CommandParameter, "Diff") && button.GetVisualDescendants().OfType<TextBlock>()
                        .Any(label => label.IsEffectivelyVisible && label.Text == "+1") &&
                    button.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible && label.Text == "-0"));
            bool OriginalOwner() => vm.ActiveThread?.ThreadId == own.ThreadId && CurrentProjectId() == project &&
                CurrentDirectory() == repo && vm.ComposerText == draft && composer.Text == draft && !vm.IsRightPanelOpen;
            bool Durable() => reader.ReadComposerDraft(own.ThreadId) == draft && reader.ReadComposerDraft(other.ThreadId) == peerDraft &&
                reader.GetThread(own.ThreadId)?.Turns.Count == 0 && reader.GetThread(other.ThreadId)?.Turns.Count == 0 &&
                reader.ReadComposerQueue().Count == 0 && reader.ReadSetting("project.location:" + project) == repo &&
                reader.ReadSetting("project.location:" + peerProject) == peer && File.ReadAllText(peerFile) == "independent non-repository text\n" &&
                !Directory.Exists(Path.Combine(peer, ".git"));
            bool CheckoutUntouched() => File.ReadAllText(file) == changed && File.ReadAllBytes(index).SequenceEqual(indexBefore) &&
                Git("rev-parse", "HEAD") == head && Git("symbolic-ref", "HEAD") == "refs/heads/fixture-main" &&
                Git("for-each-ref", "--format=%(refname):%(objectname)") == refs && Git("show", ":README.md") == original.TrimEnd('\n') &&
                Git("remote") == "" && !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD"));
            string? ProbeRoot(string directory)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                return Task.Run(() => service.GetRepositoryRootAsync(directory, deadline.Token)).GetAwaiter().GetResult();
            }
            string? ProbeBranch(string directory)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                return Task.Run(() => service.GetCurrentBranchAsync(directory, deadline.Token)).GetAwaiter().GetResult();
            }
            void CompleteRead()
            {
                var task = (Task)request.Invoke(vm, null)!;
                Wait(() => task.IsCompleted, "existing native local Details observation receipt completed");
                task.GetAwaiter().GetResult();
                Pump(100);
            }
            void Open()
            {
                Wait(() => !pane.IsEffectivelyVisible && !vm.ShowInlineThreadDetails, "actual inspector is closed before physical open");
                ClickToolbar();
                Wait(() => pane.IsEffectivelyVisible && vm.ShowInlineThreadDetails, "actual physical toolbar mounts inline Details");
            }
            void Close()
            {
                ClickToolbar();
                Wait(() => !pane.IsEffectivelyVisible && !vm.ShowInlineThreadDetails, "actual physical toolbar closes Details");
            }
            void ClickToolbar()
            {
                Point point = default;
                Wait(() => toolbar.IsEffectivelyVisible && toolbar.IsEffectivelyEnabled &&
                    toolbar.TranslatePoint(new Point(toolbar.Bounds.Width / 2, toolbar.Bounds.Height / 2), window) is { } sample &&
                    window.InputHitTest(point = sample) is Visual hit && (toolbar == hit || toolbar.IsVisualAncestorOf(hit)),
                    "actual native Details toolbar owns the current pointer target");
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(350);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("GH_REPO", savedGhRepo);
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
            Require(result.ExitCode == 0, "isolated local fixture Git completed: " + result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
        static void Wait(Func<bool> ready, string message)
        {
            var timer = Stopwatch.StartNew();
            while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(10)) Pump(20);
            Require(ready(), message);
        }
    }
}
