using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSelectedCommitReview()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-native-commit-review-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var repo = temp.FullName;
            var readme = Path.Combine(repo, "README.md");
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(repo, ".git", "no-hooks"));
            File.WriteAllText(readme, "# test\n");
            Commit("seed", "README.md");
            var root = Git("rev-parse", "HEAD");
            Git("switch", "-qc", "feature/merge-preview");
            Git("switch", "-qc", "feature/side");
            File.WriteAllText(readme, "# side commit\n");
            Commit("side change", "README.md");
            Git("switch", "-q", "feature/merge-preview");
            File.WriteAllText(Path.Combine(repo, "feature.txt"), "feature commit\n");
            Commit("feature change", "feature.txt");
            var firstParent = Git("rev-parse", "HEAD");
            Git("merge", "--no-ff", "--no-edit", "feature/side");
            var merge = Git("rev-parse", "HEAD");
            Git("switch", "-qc", "feature/elsewhere", "refs/heads/main");
            File.WriteAllText(Path.Combine(repo, "elsewhere.txt"), "elsewhere\n");
            Commit("elsewhere change", "elsewhere.txt");
            var elsewhere = Git("rev-parse", "HEAD");
            Git("switch", "-q", "feature/merge-preview");
            File.WriteAllText(readme, "# dirty tree\n");
            Git("config", "branch.feature/merge-preview.t3-merge-base-ref", "refs/heads/main");
            var indexPath = Path.Combine(repo, ".git", "index");
            var index = File.ReadAllBytes(indexPath);

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, repo) is null, "the real worktree is selected");
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 700, Height = 730, Content = panel };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => !vm.IsDiffLoading && vm.DiffCompareRef == "main" && vm.InspectorDiffFiles.Count == 2,
                "live Changes contains its own branch and dirty changes independently");
            var open = panel.FindControl<Button>("OpenCommitReviewButton")
                ?? throw new InvalidOperationException("Changes offers explicit read-only review of a selected Git commit");
            Click(open);
            var input = panel.FindControl<TextBox>("SelectedCommitReviewInput")!;
            var submit = panel.FindControl<Button>("LoadSelectedCommitReviewButton")!;
            var range = panel.FindControl<TextBlock>("SelectedCommitReviewRange")!;
            var paths = panel.FindControl<ItemsControl>("SelectedCommitReviewFiles")!;
            var patch = panel.FindControl<TextBox>("SelectedCommitReviewPatch")!;
            var old = panel.FindControl<TextBox>("SelectedCommitReviewOldContents")!;
            var current = panel.FindControl<TextBox>("SelectedCommitReviewNewContents")!;

            input.Text = elsewhere;
            Click(submit);
            Wait(() => paths.Items.Count == 1 && FileName(paths.Items[0]) == "elsewhere.txt",
                "selected commit from a different local branch shows only its own files");
            input.Text = merge;
            Click(submit);
            Wait(() => paths.Items.Count == 1 && FileName(paths.Items[0]) == "README.md" &&
                range.Text?.Contains(firstParent, StringComparison.Ordinal) == true &&
                range.Text.Contains(merge, StringComparison.Ordinal),
                "the selected merge is compared to its first parent, not the live Changes base");
            Require(patch.Text?.Contains("+# side commit", StringComparison.Ordinal) == true &&
                !patch.Text.Contains("dirty tree", StringComparison.Ordinal) && !patch.Text.Contains("feature.txt", StringComparison.Ordinal),
                "the commit patch excludes live worktree changes and the first parent's own file");

            Button? file = null;
            Wait(() => (file = paths.GetVisualDescendants().OfType<Button>().SingleOrDefault(
                button => button.IsEffectivelyVisible && FileName(button.DataContext) == "README.md")) is not null,
                "the selected commit README can be opened");
            Click(file!);
            Wait(() => patch.Text?.Contains("+# side commit", StringComparison.Ordinal) == true &&
                old is { IsEffectivelyVisible: true, Text: "# test\n" } &&
                current is { IsEffectivelyVisible: true, Text: "# side commit\n" },
                "the file-scoped patch and both complete texts are read from the selected commit pair");
            Require(Git("rev-parse", "HEAD") == merge && File.ReadAllText(readme) == "# dirty tree\n" &&
                index.SequenceEqual(File.ReadAllBytes(indexPath)) && !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                "historical review never changes checkout, local edits, staging or network state");

            input.Text = root;
            Click(submit);
            Wait(() => !vm.IsCommitReviewBusy && range.Text?.Contains(root, StringComparison.Ordinal) == true &&
                patch.Text?.Contains("+# test", StringComparison.Ordinal) == true,
                "a true root commit compares to the empty tree");
            var metadata = panel.FindControl<Button>("LoadRootCommitMetadataButton")!;
            var trace = Path.Combine(repo, ".git", "metadata-trace.ndjson");
            const string traceKey = "GIT_TRACE2_EVENT";
            var previousTrace = Environment.GetEnvironmentVariable(traceKey);
            try
            {
                Environment.SetEnvironmentVariable(traceKey, trace);
                Click(metadata);
                Wait(() => !vm.IsCommitReviewBusy && paths.Items.Count == 1 && FileName(paths.Items[0]) == "README.md" &&
                    string.IsNullOrEmpty(patch.Text), "root metadata lists files without rendering a patch");
            }
            finally { Environment.SetEnvironmentVariable(traceKey, previousTrace); }
            var operations = File.ReadLines(trace).Select(line =>
            {
                using var frame = JsonDocument.Parse(line);
                return frame.RootElement.TryGetProperty("event", out var kind) && kind.GetString() == "start" &&
                    frame.RootElement.TryGetProperty("argv", out var args)
                    ? args.EnumerateArray().Select(arg => arg.GetString()).ToArray() : [];
            }).ToArray();
            Require(operations.Any(args => args.Contains("--numstat")) &&
                operations.All(args => !args.Contains("--src-prefix=a/")),
                "native root metadata actually invokes the list-only Git path and never asks Git for a patch");
            Wait(() => (file = paths.GetVisualDescendants().OfType<Button>().SingleOrDefault(
                button => button.IsEffectivelyVisible && FileName(button.DataContext) == "README.md")) is not null,
                "the deferred root README can be opened on demand");
            Click(file!);
            Wait(() => old is { IsEffectivelyVisible: true, Text: "" } &&
                current is { IsEffectivelyVisible: true, Text: "# test\n" },
                "deferred root file reads the new complete text and empty old side");
            Require(Git("rev-parse", "HEAD") == merge && File.ReadAllText(readme) == "# dirty tree\n" &&
                index.SequenceEqual(File.ReadAllBytes(indexPath)), "root metadata and file review never mutate current working data");

            void Commit(string subject, string file) { Git("add", "--", file); Git("commit", "-qm", subject); }
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            static string? FileName(object? row) => row?.GetType().GetProperty("RelativePath")?.GetValue(row) as string;
            string Git(params string[] args)
            {
                var fixture = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", args, deadline.Token,
                    environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                        ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
                Require(fixture.ExitCode == 0, fixture.StdErr);
                return fixture.StdOut.TrimEnd('\r', '\n');
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            temp.Delete(recursive: true);
        }

        static void Wait(Func<bool> predicate, string reason)
        {
            var timer = Stopwatch.StartNew();
            while (!predicate() && timer.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(predicate(), reason);
        }
    }
}
