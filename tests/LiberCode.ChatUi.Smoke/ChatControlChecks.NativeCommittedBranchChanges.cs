using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCommittedBranchChanges()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-committed-changes-fixture";
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("repo").FullName;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Git("init", "-qb", "main");
        Git("config", "user.name", "Fixture");
        Git("config", "user.email", "fixture@example.invalid");
        Git("config", "commit.gpgsign", "false");
        Git("config", "core.hooksPath", Path.Combine(repo, ".git", "no-hooks"));
        Write("README.md", "root\n");
        Write("dirty.txt", "original\n");
        Commit("base", "README.md", "dirty.txt");
        var basis = Git("rev-parse", "HEAD");
        Git("switch", "-qc", "work");
        Write("README.md", "root\ncommitted change\n");
        Commit("first branch commit", "README.md");
        Write("committed.txt", "branch only\n");
        Commit("second branch commit", "committed.txt");
        var head = Git("rev-parse", "HEAD");
        Git("config", "branch.work.t3-merge-base-ref", "refs/heads/main");
        Write("README.md", "root\ncommitted change\nunstaged third line\n");
        Write("dirty.txt", "dirty tracked content\n");
        Write("staged.txt", "staged but not committed\n");
        Git("add", "--", "staged.txt");
        Write("untracked.txt", "untracked local edit\n");
        string[] live = ["README.md", "committed.txt", "dirty.txt", "staged.txt", "untracked.txt"];
        string[] committed = ["README.md", "committed.txt"];
        var checkoutBytes = live.ToDictionary(path => path, path => File.ReadAllBytes(Path.Combine(repo, path)));
        var indexPath = Path.Combine(repo, ".git", "index");
        var index = File.ReadAllBytes(indexPath);
        var refs = Git("show-ref");

        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, repo);
        var first = store.CreateThread(project, "Fixture", "Commit inspection owner", Selection);
        var other = store.CreateThread(project, "Fixture", "Other conversation in the same checkout", Selection);
        store.WriteComposerDraft(first.ThreadId, "Keep this first draft");
        store.WriteComposerDraft(other.ThreadId, "Keep this other draft");
        var vm = new MainWindowViewModel(store) { ActiveThread = first, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 790, Height = 740, Content = panel };
        try
        {
            window.Show();
            window.Activate();
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => window.IsActive && vm.IsDiffTab && !vm.IsDiffLoading && LivePaths().SequenceEqual(live),
                "the real Changes pane includes committed, tracked dirty, staged and untracked files");
            var trigger = panel.FindControl<Button>("OpenCommittedBranchChangesButton");
            Require(trigger is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "the complete local Changes scope with an exact base exposes a committed-only disclosure");
            var disclosure = panel.FindControl<StackPanel>("CommittedBranchChangesPanel")!;
            var list = panel.FindControl<ItemsControl>("CommittedBranchChangesFiles")!;
            var range = panel.FindControl<TextBlock>("CommittedBranchChangesRange")!;
            Require(!disclosure.IsVisible && list.Items.Count == 0, "committed-only review is explicitly opened, not automatic");
            Press(trigger!);
            WaitFor(() => disclosure.IsVisible && RenderedPaths().SequenceEqual(committed),
                "the native read-only list physically shows only files changed between the immutable commits");
            Require(range is { IsEffectivelyVisible: true } && range.Text?.Contains("refs/heads/main", StringComparison.Ordinal) == true &&
                ToolTip.GetTip(range) is string fullRange && fullRange.Contains(basis, StringComparison.Ordinal) &&
                fullRange.Contains(head, StringComparison.Ordinal) &&
                list.GetVisualDescendants().OfType<Button>().All(b => !b.IsEffectivelyVisible) &&
                list.Items.Count == committed.Length &&
                list.Items.Cast<GitFileDiffEntry>().Single(entry => entry.RelativePath == "README.md") is { AddedLines: 1, RemovedLines: 0 } &&
                LivePaths().SequenceEqual(live),
                "the old tracked file has only its committed addition in the immutable scope, and no live action or row is reused");

            Press(trigger!);
            WaitFor(() => !vm.IsCommittedBranchChangesOpen && !disclosure.IsVisible &&
                vm.CommittedBranchChangesFiles.Count == 0 && string.IsNullOrEmpty(vm.CommittedBranchChangesRange),
                "closing the historical disclosure hides and clears that presentation");
            Press(trigger!);
            WaitFor(() => disclosure.IsVisible && RenderedPaths().SequenceEqual(committed),
                "the same exact owner can reopen its committed-only snapshot");
            vm.ActiveThread = other;
            WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId && !vm.IsDiffLoading &&
                !vm.IsCommittedBranchChangesOpen && !disclosure.IsVisible && vm.CommittedBranchChangesFiles.Count == 0 && LivePaths().SequenceEqual(live),
                "another conversation in the same checkout cannot inherit historical rows from the previous owner");
            Require(Git("rev-parse", "HEAD") == head && Git("symbolic-ref", "HEAD") == "refs/heads/work" &&
                Git("show-ref") == refs && File.ReadAllBytes(indexPath).SequenceEqual(index) &&
                checkoutBytes.All(pair => File.ReadAllBytes(Path.Combine(repo, pair.Key)).SequenceEqual(pair.Value)) &&
                !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")) &&
                reader.ReadComposerDraft(first.ThreadId) == "Keep this first draft" &&
                reader.ReadComposerDraft(other.ThreadId) == "Keep this other draft" && reader.ReadComposerQueue().Count == 0,
                "committed review preserves checkout, refs, index, every working file and unrelated workspace drafts");
            Console.WriteLine("Native committed branch changes: separate immutable paths/counts, unchanged live Changes and owner isolation.");

            string[] LivePaths() => vm.InspectorDiffFiles.Select(row => row.RelativePath).Order(StringComparer.Ordinal).ToArray();
            string[] RenderedPaths() => list.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible && text.Bounds.Height > 0 && text.Text is { } path && committed.Contains(path))
                .Select(text => text.Text!).Order(StringComparer.Ordinal).ToArray();
            void Press(Button button)
            {
                button.BringIntoView();
                Pump(80);
                var point = Center(button, window);
                Require(window.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "the actual disclosure button owns the pointer hit");
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        void Write(string path, string value) => File.WriteAllText(Path.Combine(repo, path), value);
        void Commit(string subject, params string[] paths)
        {
            Git(["add", "--", .. paths]);
            Git("commit", "-qm", subject);
        }
        string Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", args, deadline.Token,
                environment: new Dictionary<string, string>
                {
                    ["GIT_ALLOW_PROTOCOL"] = "",
                    ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                    ["GIT_OPTIONAL_LOCKS"] = "0",
                })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "fixture-local Git command succeeded: " + string.Join(' ', args) + "\n" + result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }
}
