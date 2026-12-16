using System.Collections.Concurrent;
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
    internal static void NativeDetailsSummaryOnly()
    {
        // Native equivalent of frozen vcs.test.ts:260 (56d239a2c6db3d58).
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string original = "before-summary-fixture\n";
        const string changed = "after-summary-fixture\n";
        const string untracked = "new untracked one\nnew untracked two\n";
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("checkout").FullName;
        var trackedPath = Path.Combine(repo, "tracked.txt");
        var untrackedPath = Path.Combine(repo, "untracked.txt");
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Git("init", "-qb", "fixture");
        File.WriteAllText(trackedPath, original);
        Git("add", "--", "tracked.txt");
        Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
            "-c", $"core.hooksPath={Path.Combine(fixture.Root.FullName, "no-hooks")}", "commit", "-qm", "fixture");
        File.WriteAllText(trackedPath, changed);
        File.WriteAllText(untrackedPath, untracked);
        var indexPath = Path.Combine(repo, ".git", "index");
        var index = File.ReadAllBytes(indexPath);
        var head = Git("rev-parse", "HEAD").Trim();
        var commands = new ConcurrentQueue<(string[] Args, string Body)>();
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        const string project = "details-summary-fixture";
        store.WriteSetting("project.location:" + project, repo);
        var thread = store.CreateThread(project, "Fixture", "Summary-only Details", Selection);
        var vm = new MainWindowViewModel(store)
        {
            ActiveThread = thread, IsRightPanelOpen = false, IsThreadDetailsOpen = false, IsSidebarOpen = true
        };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var machine = new ProjectMachine(command: async (cwd, exe, args, input, environment, cancellation) =>
        {
            if (exe != "git" || !ProjectMachine.Local.SamePath(cwd, repo))
                throw new InvalidOperationException("Only local Git reads in the disposable fixture are allowed.");
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellation);
            var result = await ProjectMachine.Local.RunAsync(repo, "git", args, linked.Token, input: input, environment: Restricted(environment));
            commands.Enqueue((args.ToArray(), result.StdOut));
            return result;
        });
        typeof(MainWindowViewModel).GetField("_gitWorkspace", hidden)!.SetValue(vm, new GitWorkspaceService(machine));
        var window = new MainWindow { DataContext = vm, Width = 1440, Height = 840 };
        window.Show();
        window.Activate();
        try
        {
            var toolbar = window.FindControl<Button>("ClosedPanelDetailsButton")!;
            var pane = window.FindControl<Border>("DetailsPane")!;
            var details = (ThreadDetails)pane.Child!;
            Pump(180);
            Require(toolbar.IsEffectivelyVisible && !pane.IsEffectivelyVisible && vm.ActiveThread?.ThreadId == thread.ThreadId,
                "the actual Details toolbar is ready while the owner starts with no open inspector");
            Click(window, toolbar);
            Button? ChangesButton() => details.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && Equals(button.CommandParameter, "Diff"));
            WaitFor(() => pane.IsEffectivelyVisible && ChangesButton() is { } button &&
                button.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible && label.Text == "+3") &&
                button.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible && label.Text == "-1"),
                "actual mounted Details renders +3/-1 from the tracked replacement and two real untracked lines");
            var summary = commands.ToArray();
            Require(summary.Any(call => call.Args.Contains("diff")) &&
                summary.Any(call => call.Args.Contains("ls-files") && call.Args.Contains("--others")) &&
                vm.DetailsBranchName == "fixture" && !vm.IsRightPanelOpen,
                "passive Details reads real local branch and changes, with no open Changes pane");
            Console.WriteLine("Native Details summary preflight: exact mounted +3/-1 from a real tracked and untracked checkout.");
            Require(!summary.Any(call => IsUnifiedPatchCommand(call.Args) ||
                call.Body.StartsWith("diff --git ", StringComparison.Ordinal)),
                "W1062 red: default mounted Details must not request a unified worktree patch to render its counts.");
            Require(summary.Any(call => call.Args.Contains("diff") && call.Args.Contains("--raw") &&
                call.Args.Contains("--numstat") && call.Args.Contains("-z") &&
                call.Body.Contains("1\t1\ttracked.txt\0", StringComparison.Ordinal)),
                "the real tracked status comes from NUL-delimited count metadata, not the absence of any diff read");

            Click(window, ChangesButton()!);
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            StackPanel? Row(string name) => inspector.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(row =>
                row.Name == "DiffChangeFileRow" && row.IsEffectivelyVisible &&
                row.DataContext is DiffFileGroupViewModel item && item.RelativePath == name);
            SelectableTextBlock? PatchLine(string text) => Row("tracked.txt")?.GetVisualDescendants()
                .OfType<SelectableTextBlock>().FirstOrDefault(line => line.IsEffectivelyVisible && line.Text == text);
            WaitFor(() => vm.IsRightPanelOpen && inspector.IsEffectivelyVisible && !vm.IsDiffLoading &&
                Row("tracked.txt") is not null && Row("untracked.txt") is not null,
                "clicking the actual Details row opens Changes and paints both native file rows");
            if (PatchLine(changed.TrimEnd()) is null && Row("tracked.txt")!.DataContext is DiffFileGroupViewModel { IsExpanded: false })
                Click(window, Row("tracked.txt")!.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Command == vm.ToggleDiffFileExpandedCommand));
            WaitFor(() => PatchLine(changed.TrimEnd()) is not null && PatchLine(original.TrimEnd()) is not null &&
                commands.ToArray().Skip(summary.Length).Any(call => IsUnifiedPatchCommand(call.Args) &&
                    call.Body.Contains("+" + changed, StringComparison.Ordinal) &&
                    call.Body.Contains("-" + original, StringComparison.Ordinal)),
                "explicit actual Changes renders real before/after patch text from Git, not its count-only default projection");
            Require(File.ReadAllBytes(indexPath).SequenceEqual(index) && Git("rev-parse", "HEAD").Trim() == head &&
                File.ReadAllText(trackedPath) == changed && File.ReadAllText(untrackedPath) == untracked &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "the exact Git index, HEAD, working files and conversation remain unchanged");
            Console.WriteLine("Native Details summary: no default unified patch, explicit Changes renders the real tracked patch.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            lifetime.Cancel();
        }

        string Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", args, lifetime.Token,
                environment: Restricted(null))).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "local-only sandbox Git fixture command completed");
            return result.StdOut;
        }

        static bool IsUnifiedPatchCommand(IReadOnlyList<string> args) => args.Contains("diff") &&
            !args.Any(arg => arg is "--numstat" or "--shortstat" or "--stat" or "--raw" or "--name-only" or "--name-status" or "--quiet" or "--no-patch");

        static Dictionary<string, string> Restricted(IReadOnlyDictionary<string, string>? environment)
        {
            var result = environment?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
            result["GIT_ALLOW_PROTOCOL"] = "file";
            result["GIT_CONFIG_NOSYSTEM"] = "1";
            result["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            result["GIT_OPTIONAL_LOCKS"] = "0";
            result["GIT_TERMINAL_PROMPT"] = "0";
            return result;
        }
    }
}
