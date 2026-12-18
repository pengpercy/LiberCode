using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSelectedCommitRenamePathCollision()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-native-commit-rename-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        MainWindowViewModel? vm = null;
        Window? window = null;
        var repo = temp.FullName;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(repo, ".git", "no-hooks"));
            const string original = "unique original rename payload\nsecond native fixture line\n";
            const string child = "unrelated newly nested file\n";
            const string dirty = "uncommitted working file\n";
            var source = Path.Combine(repo, "a.txt");
            var destination = Path.Combine(repo, "b.txt");
            File.WriteAllText(source, original);
            Git("add", "--", "a.txt");
            Git("commit", "-qm", "original");
            var parent = Git("rev-parse", "HEAD").TrimEnd();
            Git("mv", "--", "a.txt", "b.txt");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "child.txt"), child);
            Git("add", "--", "a.txt/child.txt");
            Git("commit", "-qm", "rename and add unrelated descendant");
            var head = Git("rev-parse", "HEAD").TrimEnd();
            var exact = Git("--literal-pathspecs", "-c", "core.quotepath=false", "-c", "diff.suppressBlankEmpty=false",
                "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--find-renames", "--no-relative",
                "--src-prefix=a/", "--dst-prefix=b/", "--submodule=short", "--ignore-submodules=none",
                parent, head, "--", "a.txt", "b.txt");
            Require(exact.Contains("diff --git a/a.txt/child.txt b/a.txt/child.txt\n", StringComparison.Ordinal) &&
                exact.Contains("diff --git a/a.txt b/b.txt\n", StringComparison.Ordinal) &&
                exact.Contains("rename from a.txt\nrename to b.txt\n", StringComparison.Ordinal),
                "real Git's two literal file pathspecs emit the rename and the unrelated nested addition");
            var branch = Git("symbolic-ref", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(repo, ".git", "index"));
            File.WriteAllText(destination, dirty);

            vm = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, repo) is null, "the real local repository is selected");
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 780, Height = 820, Content = panel };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Diff");
            Press(panel.FindControl<Button>("OpenCommitReviewButton")!);
            var input = panel.FindControl<TextBox>("SelectedCommitReviewInput")!;
            input.Text = head;
            Press(panel.FindControl<Button>("LoadSelectedCommitReviewButton")!);
            var list = panel.FindControl<ItemsControl>("SelectedCommitReviewFiles")!;
            var patch = panel.FindControl<TextBox>("SelectedCommitReviewPatch")!;
            var old = panel.FindControl<TextBox>("SelectedCommitReviewOldContents")!;
            var current = panel.FindControl<TextBox>("SelectedCommitReviewNewContents")!;
            Button? row = null;
            WaitFor(() => !vm.IsCommitReviewBusy && list.Items.Count == 2 &&
                (row = list.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.DataContext is GitFileDiffEntry
                        { RelativePath: "b.txt", PreviousPath: "a.txt", Status: "R" })) is not null,
                "the mounted historical review lists the real rename and sibling");
            Press(row!);
            WaitFor(() => !vm.IsCommitReviewBusy && old is { IsEffectivelyVisible: true, Text: original } &&
                current is { IsEffectivelyVisible: true, Text: original } &&
                patch.Text?.Contains("rename to b.txt", StringComparison.Ordinal) == true,
                "selected file shows both complete original texts from the immutable commit");
            Console.WriteLine("W1111 native preflight: real Git returns two sections; the mounted rename shows both correct immutable texts.");
            Require(patch.Text?.StartsWith("diff --git a/a.txt b/b.txt\n", StringComparison.Ordinal) == true &&
                !patch.Text.Contains("a.txt/child.txt", StringComparison.Ordinal) &&
                !patch.Text.Contains(child.TrimEnd(), StringComparison.Ordinal),
                "W1111 red: the mounted selected rename must exclude the unrelated pathspec descendant.");

            // Exact frozen upstream case through the production seam, in addition to real Git above.
            var selector = typeof(GitWorkspaceService).GetMethod("SelectCommitReviewPatchSection", BindingFlags.Static | BindingFlags.NonPublic)!;
            const string aToB = "diff --git a/a.ts b/b.ts\nrename from a.ts\nrename to b.ts\n";
            const string bToA = "diff --git a/b.ts b/a.ts\nrename from b.ts\nrename to a.ts\n";
            const string gone = "diff --git a/gone.ts b/gone.ts\ndeleted file mode 100644\n--- a/gone.ts\n+++ /dev/null\n";
            var both = aToB + bToA + gone;
            var renamed = new GitFileDiffEntry("R", "a.ts", 0, 0, []) { PreviousPath = "b.ts" };
            var deleted = new GitFileDiffEntry("D", "gone.ts", 0, 0, []);
            Require((string?)selector.Invoke(null, [both, renamed]) == bToA &&
                (string?)selector.Invoke(null, [both, deleted]) == gone &&
                selector.Invoke(null, [both + bToA, renamed]) is null,
                "the exact frozen swapped destinations select the exact rename/deletion and reject duplicate destinations");
            Require(Git("rev-parse", "HEAD").TrimEnd() == head && Git("symbolic-ref", "HEAD") == branch &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(repo, ".git", "index"))) &&
                File.ReadAllText(destination) == dirty && !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                "selected-commit inspection cannot alter the checkout, working file, index or network state");
            Console.WriteLine("W1111 native selected commit section: isolated one real rename and matched the exact frozen destination/deletion.");
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
            temp.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", args, deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut;
        }

        void Press(Control target)
        {
            Point point = default;
            var mounted = window!;
            WaitFor(() => target.IsEffectivelyVisible && target.IsEffectivelyEnabled, "the real control is available");
            target.BringIntoView();
            WaitFor(() => target.IsArrangeValid && target.Bounds.Width > 0 && target.Bounds.Height > 0 &&
                mounted.InputHitTest(point = Center(target, mounted)) is Visual hit &&
                (hit == target || target.IsVisualAncestorOf(hit)), "the native review click reaches its bound control");
            mounted.MouseMove(point);
            mounted.MouseDown(point, MouseButton.Left);
            mounted.MouseUp(point, MouseButton.Left);
        }

        static void WaitFor(Func<bool> condition, string message)
        {
            var start = Stopwatch.StartNew();
            while (!condition() && start.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(condition(), message);
        }
    }
}
