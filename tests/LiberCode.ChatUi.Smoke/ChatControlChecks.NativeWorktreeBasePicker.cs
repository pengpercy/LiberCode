using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorktreeBasePicker()
    {
        var root = Directory.CreateTempSubdirectory("libercode-native-base-picker-");
        var repo = root.CreateSubdirectory("project").FullName;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Window? window = null;
        try
        {
            const string projectId = "native-base-picker";
            Git("init", "-qb", "main");
            File.WriteAllText(Path.Combine(repo, "tracked.txt"), "initial\n");
            Git("add", "--", "tracked.txt");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c",
                "commit.gpgsign=false", "commit", "-qm", "Initial");
            const string sigmaBranch = "feature/ΟΣΑ";
            const string sigmaRef = "refs/heads/" + sigmaBranch;
            Git("branch", sigmaBranch);
            Git("branch", "develop");
            Git("branch", OperatingSystem.IsLinux() ? "Main" : "Main-nav");
            Git("remote", "add", "origin", Path.Combine(root.FullName, "inert"));
            Git("update-ref", "refs/remotes/origin/main", "HEAD");
            Git("update-ref", "refs/remotes/origin/feature/main-nav", "HEAD");
            var head = Git("symbolic-ref", "HEAD");
            var refs = Git("for-each-ref", "--format=%(refname)%09%(objectname)");
            var index = File.ReadAllBytes(Path.Combine(repo, ".git", "index"));

            var options = MakeOptions();
            var panel = new WorktreeDraftPanel { DataContext = options };
            window = new Window { Content = panel, Width = 460, Height = 620 };
            window.Show();
            var expander = panel.GetVisualDescendants().OfType<Expander>().Single();
            expander.IsExpanded = true;
            Wait(() => expander.IsEffectivelyVisible &&
                expander.GetVisualDescendants().OfType<TextBox>().Any(input => input.IsEffectivelyVisible),
                "the existing native worktree base field is fully mounted before invoking search");
            var invoke = panel.FindControl<Button>("OpenWorktreeBasePicker");
            Wait(() => invoke?.IsEffectivelyVisible == true,
                "the actual worktree base picker is available beside the manual field");

            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var queries = 0;
            async Task<(int ExitCode, string StdOut, string StdErr)> HoldSecondRead(string cwd, string exe,
                IReadOnlyList<string> args, string? input, IReadOnlyDictionary<string, string>? env, CancellationToken token)
            {
                var result = await ProjectMachine.Local.RunAsync(cwd, exe, args, token, input, env);
                if (args is ["remote"] && Interlocked.Increment(ref queries) == 2)
                {
                    pending.TrySetResult();
                    await release.Task;
                }
                return result;
            }
            typeof(WorktreeDraftOptions).GetField("_baseRefGit", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(options, new GitWorkspaceService(new ProjectMachine(command: HoldSecondRead)));
            Click(window, invoke!);
            var search = panel.FindControl<TextBox>("WorktreeBaseSearch")!;
            var choices = panel.FindControl<ListBox>("WorktreeBaseChoices")!;
            Wait(() => Shows("develop") && Shows("main"), "the picker first displays real refs from the selected checkout");
            Require(search.Focus(), "the actual search field takes focus");
            search.Text = "main";
            Wait(() => pending.Task.IsCompletedSuccessfully,
                "the new local Git ref query is genuinely pending before selection");
            Require(!Shows("develop") && choices.SelectedItem is GitDiffBaseReference { FullName: "refs/heads/main" },
                "pending results hide the retained nonmatching develop and highlight exact local main before case variants or remote");
            var changes = 0;
            options.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(WorktreeDraftOptions.BaseBranch)) changes++;
            };
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Wait(() => options.BaseBranch == "main" && !search.IsEffectivelyVisible, "one Enter commits the highlighted local main");
            Require(changes == 1 && Selected(options) == "refs/heads/main",
                "Enter applies only one choice and keeps its canonical identity separate from displayed main");
            release.TrySetResult();
            Pump(125);
            Require(!search.IsEffectivelyVisible && changes == 1 && options.BaseBranch == "main",
                "late completion cannot reopen the picker or select again");

            var database = Path.Combine(root.FullName, "workspaces.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("project.location:" + projectId, repo);
            var preferences = new NewThreadDraftPreferences(repo, null, null, null, true, options.BaseBranch, false);
            typeof(NewThreadDraftPreferences).GetProperty("SelectedBaseReference")!.SetValue(preferences, Selected(options));
            Require(store.WriteNewThreadDraft(projectId, "unsent work", null, preferences) is not null,
                "the real SQLite draft stores the selected ref metadata");
            var saved = store.ReadNewThreadDraft(projectId)!.Preferences!;
            var reopened = MakeOptions();
            typeof(WorktreeDraftOptions).GetMethod("RestoreBaseBranch", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(reopened, [saved.BaseBranch, Selected(saved)]);
            Require(reopened.BaseBranch == "main" && Selected(reopened) == "refs/heads/main",
                "rehydration keeps the canonical selected ref without exposing it in the manual input");
            var manual = panel.FindControl<TextBox>("WorktreeBaseManual")!;
            manual.Text = "handwritten/custom";
            Wait(() => options.BaseBranch == "handwritten/custom" && Selected(options) is null,
                "ordinary manual input remains available and clears prior exact-picker ownership");

            // Frozen baseRefChoices.test.ts:6–24, on the worktree base
            // picker itself rather than the separate checkout switcher.
            Click(window, invoke!);
            Wait(() => search.IsEffectivelyVisible && Shows(sigmaBranch),
                "worktree base picker loads the real local Greek branch");
            Require(search.Focus(), "the worktree base search accepts input");
            foreach (var query in new[] { "feature/ΟΣ", "feature/οσ" })
            {
                search.SelectAll();
                window.KeyTextInput(query);
                Wait(() => search.Text == query && choices.Items.Count == 1 &&
                    choices.SelectedItem is GitDiffBaseReference { Label: sigmaBranch, FullName: sigmaRef },
                    $"worktree base query {query} returns only the original Greek label and exact full ref");
            }
            var beforeSigmaEnter = changes;
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Wait(() => options.BaseBranch == sigmaBranch && !search.IsEffectivelyVisible,
                "Enter chooses the Greek base without changing its casing");
            Require(changes == beforeSigmaEnter + 1 && Selected(options) == sigmaRef,
                "Enter applies one exact full Greek ref to the draft only");

            Require(Git("symbolic-ref", "HEAD") == head && Git("for-each-ref", "--format=%(refname)%09%(objectname)") == refs &&
                File.ReadAllBytes(Path.Combine(repo, ".git", "index")).SequenceEqual(index) &&
                !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                "browsing, selecting, and editing never changes refs, checkout, or index and never fetches");

            bool Shows(string label) => choices.Items.OfType<GitDiffBaseReference>().Any(choice => choice.Label == label);
            WorktreeDraftOptions MakeOptions()
            {
                var choice = new WorktreeDraftOptions(new ProjectOption(projectId, "Fixture", "local", repo),
                    () => null, () => null, _ => null);
                choice.WorkspaceMode = choice.WorkspaceModes.Single(item => item.Value == "worktree");
                return choice;
            }
        }
        finally
        {
            release.TrySetResult();
            window?.Close();
            root.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var process = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", args, timeout.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" }));
            var result = process.GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static string? Selected(object source) => source.GetType().GetProperty("SelectedBaseReference")!.GetValue(source) as string;
        static void Wait(Func<bool> condition, string description)
        {
            for (var i = 0; i < 210 && !condition(); i++) Pump(20);
            Require(condition(), description);
        }
    }
}
