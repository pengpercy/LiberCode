using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen BranchToolbar.logic.test.ts:39 / 35b5295d5f8fbc70,
    // second local vector only: keep the conversation's saved branch visible
    // while an actual local checkout read is pending. The value is never
    // authority to switch branches or claim the currently checked-out ref.
    internal static void NativeDetailsSavedBranchPending()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "saved-branch-pending", otherProject = "saved-branch-pending-peer";
        const string saved = "feature/thread", current = "feature/current", otherCurrent = "feature/peer";
        const string draft = "Keep original unsent draft.", otherDraft = "Keep independent peer draft.";
        const string pendingName = "ThreadDetailsSavedBranchPending";
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout").FullName;
        var peerRepo = fixture.Root.CreateSubdirectory("peer-checkout").FullName;
        var file = Path.Combine(repo, "tracked.txt");
        var peerFile = Path.Combine(peerRepo, "tracked.txt");
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var observed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var peerObserved = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var peerRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activeReads = 0;
        Seed(repo, saved, current, file);
        Seed(peerRepo, otherCurrent, null, peerFile);
        var originals = new[] { file, peerFile, Path.Combine(repo, ".git", "index"), Path.Combine(peerRepo, ".git", "index"),
            Path.Combine(repo, ".git", "HEAD"), Path.Combine(peerRepo, ".git", "HEAD") }
            .ToDictionary(path => path, File.ReadAllBytes);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        string targetId, peerId;
        using (var seed = new SqliteOrchestrationEngine(database))
        {
            seed.WriteSettings([("project.location:" + project, repo), ("project.location:" + otherProject, peerRepo),
                ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
            targetId = seed.CreateThread(project, "Local project", "Saved branch owner", Selection).ThreadId;
            peerId = seed.CreateThread(otherProject, "Peer project", "Unknown branch peer", Selection).ThreadId;
            seed.WriteThreadUiStates([
                new(targetId, new ThreadUiState(false, false, false, null, true, null, saved, null)),
                new(peerId, new ThreadUiState(false, false, false, null, true, null, null, null))
            ]);
            seed.WriteComposerDraft(targetId, draft);
            seed.WriteComposerDraft(peerId, otherDraft);
        }
        using var store = new SqliteOrchestrationEngine(database);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { IsRightPanelOpen = false, IsThreadDetailsOpen = false, IsSidebarOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var ui = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var language = ui.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var setLanguage = ui.GetMethod("SetLanguage")!;
        var previousLanguage = (string)language.GetValue(null)!;
        setLanguage.Invoke(null, ["English"]);

        var hook = new ProjectMachine(command: async (cwd, exe, args, input, environment, cancellation) =>
        {
            var isPeer = ProjectMachine.Local.SamePath(cwd, peerRepo);
            if (exe != "git" || (!isPeer && !ProjectMachine.Local.SamePath(cwd, repo)))
                throw new InvalidOperationException("Only exact disposable local Git fixture reads are allowed.");
            // No branch/checkout/index change, fetching, push, or external host may
            // enter this observation gate. Read operations remain real Git calls.
            var start = 0;
            while (start < args.Count)
            {
                if (args[start] is "--literal-pathspecs" or "--no-replace-objects") { start++; continue; }
                if (args[start] == "-c" && start + 1 < args.Count &&
                    args[start + 1] is "core.fsmonitor=false" or "core.hooksPath=/dev/null")
                { start += 2; continue; }
                break;
            }
            var readArgs = args.Skip(start).ToArray();
            if (readArgs.Length == 0 || readArgs[0] is not ("rev-parse" or "symbolic-ref" or "for-each-ref" or "diff" or
                 "ls-files" or "status" or "config" or "remote" or "rev-list" or "merge-base" or "show-ref" or
                 "cat-file" or "log" or "show" or "check-ref-format" or "worktree") ||
                (readArgs[0] == "config" && !readArgs.Any(a => a is "--get" or "--get-all" or "--get-regexp" or "--list" or "-l")) ||
                (readArgs[0] == "remote" && readArgs.Length > 1 && readArgs[1] != "-v") ||
                (readArgs[0] == "worktree" && (readArgs.Length < 2 || readArgs[1] != "list")))
                throw new InvalidOperationException("Only passive exact local Git observations are admitted.");
            Interlocked.Increment(ref activeReads);
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
                var result = await ProjectMachine.Local.RunAsync(cwd, "git", args, linked.Token,
                    input: input, environment: Restricted(environment));
                if (args.SequenceEqual(["rev-parse", "--abbrev-ref", "HEAD"]))
                {
                    Require(result.ExitCode == 0, "real current-branch Git read succeeds inside the fixture");
                    var output = result.StdOut.TrimEnd('\r', '\n');
                    (isPeer ? peerObserved : observed).TrySetResult(output);
                    await (isPeer ? peerRelease : release).Task.WaitAsync(linked.Token);
                }
                return result;
            }
            finally { Interlocked.Decrement(ref activeReads); }
        });
        typeof(MainWindowViewModel).GetField("_gitWorkspace", hidden)!.SetValue(vm, new GitWorkspaceService(hook));
        vm.ActiveThread = vm.Threads.Single(row => row.ThreadId == targetId);
        var window = new MainWindow { DataContext = vm, Width = 1440, Height = 840 };
        try
        {
            window.Show(); window.Activate(); Pump(180);
            var toolbar = window.FindControl<Button>("ClosedPanelDetailsButton")!;
            var pane = window.FindControl<Border>("DetailsPane")!;
            var details = (ThreadDetails)pane.Child!;
            var branch = details.FindControl<Button>("BranchDropdownButton")!;
            var mismatch = details.FindControl<TextBlock>("ThreadDetailsLocalBranchMismatch")!;
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            Require(toolbar.IsEffectivelyVisible && !pane.IsEffectivelyVisible && vm.ActiveThread?.ThreadId == targetId,
                "actual Details toolbar is mounted with the selected ordinary local thread before opening");
            Click(window, toolbar);
            Await(() => pane.IsEffectivelyVisible && observed.Task.IsCompletedSuccessfully,
                "actual Details performs the exact real current branch read and holds its observation");
            Require(observed.Task.Result == current && !release.Task.IsCompleted &&
                vm.ActiveThread?.ThreadId == targetId && !vm.IsDetailsGitAvailable &&
                !branch.IsEffectivelyVisible && !mismatch.IsEffectivelyVisible && Immutable(),
                "exact persisted ordinary conversation branch exists while actual local checkout result remains pending, live branch actions absent");
            Console.WriteLine("native saved branch pending preflight: actual Details open on exact saved ordinary branch, real different checkout read held, no live branch action or source/session mutation");
            if (Pending() is null)
                throw new InvalidOperationException("native saved branch pending red: mounted Details omits the saved ordinary branch while its real checkout read is pending");
            Await(() => Pending() is { Text: { } text } &&
                text.Contains("Saved branch", StringComparison.OrdinalIgnoreCase) &&
                text.Contains(saved, StringComparison.Ordinal) &&
                text.Contains("Reading checkout", StringComparison.OrdinalIgnoreCase),
                "mounted passive pending label explicitly distinguishes saved branch from reading current checkout");
            Require(Pending() is { IsHitTestVisible: false, Focusable: false } && !branch.IsEffectivelyVisible &&
                !vm.IsDetailsGitAvailable && !release.Task.IsCompleted && Immutable(),
                "pending saved context is not a branch action or verified checkout");
            release.TrySetResult();
            Await(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == current && branch.IsEffectivelyVisible &&
                mismatch.IsEffectivelyVisible && mismatch.Text is { } label &&
                label.Contains(saved, StringComparison.Ordinal) && label.Contains(current, StringComparison.Ordinal) && Pending() is null,
                "actual accepted checkout reveals normal branch action and existing mismatch while pending presentation retires");
            Require(Immutable(), "reading or displaying either branch changes no original Git or SQLite state");

            // An independent ordinary thread with unknown saved branch must
            // not inherit the preceding label even while its own real read waits.
            Button? peer = null;
            Await(() => (peer = sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == peerId)) is not null,
                "peer is an actual mounted sidebar conversation");
            Click(window, peer!);
            Await(() => vm.ActiveThread?.ThreadId == peerId && toolbar.IsEffectivelyVisible,
                "physical sidebar visit switches to the distinct checkout");
            if (!pane.IsEffectivelyVisible) Click(window, toolbar);
            Await(() => pane.IsEffectivelyVisible && peerObserved.Task.IsCompletedSuccessfully &&
                !vm.IsDetailsGitAvailable && !branch.IsEffectivelyVisible,
                "peer actual independent current-branch observation remains held");
            Require(peerObserved.Task.Result == otherCurrent && !peerRelease.Task.IsCompleted &&
                Pending() is null && !mismatch.IsEffectivelyVisible && Immutable(),
                "unknown saved branch peer cannot display stale branch or any actionable live branch during its own read");
            peerRelease.TrySetResult();
            Await(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == otherCurrent && branch.IsEffectivelyVisible &&
                Pending() is null && !mismatch.IsEffectivelyVisible,
                "peer completion shows only its own actual current checkout");
            Require(Immutable(), "all pending and successful local observations preserve originals, both drafts and both conversations");
            Console.WriteLine("native saved branch pending accepted: actual held native read exposes only passive saved context, completion restores live branch and mismatch, unknown peer has no stale label, originals unchanged");

            TextBlock? Pending() => details.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(block =>
                block.Name == pendingName && block.IsAttachedToVisualTree() && block.IsEffectivelyVisible && block.Bounds.Height > 0);
            bool Immutable()
            {
                var states = observer.ReadThreadUiStates();
                return originals.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                    states.TryGetValue(targetId, out var first) && first.Branch == saved && first.WorktreePath is null &&
                    states.TryGetValue(peerId, out var second) && second.Branch is null && second.WorktreePath is null &&
                    observer.ReadComposerDraft(targetId) == draft && observer.ReadComposerDraft(peerId) == otherDraft &&
                    observer.GetThread(targetId)!.Turns.Count == 0 && observer.GetThread(peerId)!.Turns.Count == 0 &&
                    observer.ReadComposerQueue().Count == 0;
            }
        }
        finally
        {
            // Always release gated real fixture reads even for the expected old red.
            release.TrySetResult(); peerRelease.TrySetResult(); lifetime.Cancel();
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            var drain = Stopwatch.StartNew();
            while (Volatile.Read(ref activeReads) != 0 && drain.Elapsed < TimeSpan.FromSeconds(2)) Pump(10);
            setLanguage.Invoke(null, [previousLanguage]);
        }

        void Seed(string directory, string initial, string? next, string path)
        {
            Run(directory, "init", "-qb", initial);
            File.WriteAllText(path, "original\n");
            Run(directory, "add", "--", "tracked.txt");
            Run(directory, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                "-c", $"core.hooksPath={Path.Combine(fixture.Root.FullName, "no-hooks")}", "commit", "-qm", "fixture");
            if (next is not null) Run(directory, "switch", "-qc", next);
            File.WriteAllText(path, "dirty local fixture\n");
        }
        void Run(string directory, params string[] args)
        {
            var output = Task.Run(() => ProjectMachine.Local.RunAsync(directory, "git", args, lifetime.Token,
                environment: Restricted(null))).GetAwaiter().GetResult();
            Require(output.ExitCode == 0, "disposable local Git preparation completed: " + output.StdErr);
        }
        static Dictionary<string, string> Restricted(IReadOnlyDictionary<string, string>? environment)
        {
            var result = environment?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal) ?? new(StringComparer.Ordinal);
            result["GIT_ALLOW_PROTOCOL"] = "";
            result["GIT_CONFIG_NOSYSTEM"] = "1";
            result["GIT_CONFIG_GLOBAL"] = "/dev/null";
            result["GIT_OPTIONAL_LOCKS"] = "0";
            result["GIT_TERMINAL_PROMPT"] = "0";
            return result;
        }
        static void Await(Func<bool> condition, string reason)
        {
            var elapsed = Stopwatch.StartNew();
            while (!condition() && elapsed.Elapsed < TimeSpan.FromSeconds(6)) Pump(15);
            Require(condition(), reason);
        }
    }
}
