using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // WorktreeBranchSync.test.ts:20. The linked peer keeps its literal path; only its label changes.
    internal static void NativeWorktreeBranchAliases()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string old = "t3/bfc349ae", stale = "t3/unify-converter-branches";
        var temp = Directory.CreateTempSubdirectory("libercode-branch-alias-");
        var repo = temp.CreateSubdirectory("repo").FullName;
        var container = temp.CreateSubdirectory("actual").FullName;
        var alternate = temp.CreateSubdirectory("other").FullName;
        var linked = Path.Combine(container, "worktree");
        var sibling = Path.Combine(alternate, "worktree");
        var link = Path.Combine(temp.FullName, "link");
        var alias = Path.Combine(link, "worktree");
        var prior = Environment.GetEnvironmentVariable("GH_REPO");
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Git(repo, "init", "-qb", "main");
            Git(repo, "config", "user.name", "Fixture");
            Git(repo, "config", "user.email", "fixture@example.invalid");
            Git(repo, "config", "commit.gpgsign", "false");
            Git(repo, "config", "core.hooksPath", Path.Combine(temp.FullName, "no-hooks"));
            Git(repo, "commit", "--allow-empty", "-qm", "base");
            Git(repo, "worktree", "add", "-qb", old, "--", linked);
            Git(repo, "worktree", "add", "-qb", "feature", "--", sibling);
            Git(linked, "switch", "--detach");
            Directory.CreateSymbolicLink(link, container);

            var database = Path.Combine(temp.FullName, "fixture.db");
            store = new SqliteOrchestrationEngine(database);
            const string project = "local-branch-sync";
            store.WriteSetting("project.location:" + project, repo);
            var generated = store.CreateThread(project, "Fixture", "generated", Selection);
            var shared = store.CreateThread(project, "Fixture", "shared", Selection);
            var root = store.CreateThread(project, "Fixture", "root", Selection);
            var other = store.CreateThread(project, "Fixture", "other", Selection);
            var archived = store.CreateThread(project, "Fixture", "archived", Selection);
            var current = store.CreateThread(project, "Fixture", "current", Selection);
            store.WriteThreadUiStates([
                new(generated.ThreadId, new(false, false, false, null, true, null, stale, linked)),
                new(shared.ThreadId, new(false, false, false, null, true, null, old, alias)),
                new(current.ThreadId, new(false, false, false, null, true, null, "union", linked)),
                new(root.ThreadId, new(false, false, false, null, true, null, "main", null)),
                new(other.ThreadId, new(false, false, false, null, true, null, "feature", sibling)),
                new(archived.ThreadId, new(false, true, true, null, false, 7, old, linked))
            ]);
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
            db.Open();
            using var audit = db.CreateCommand();
            // A competing move wins on the first write: leave its new path in SQLite,
            // record the exact attempted update and return zero changed rows to the caller.
            audit.CommandText = """
                CREATE TABLE attempts(id TEXT, branch TEXT, prior TEXT, path TEXT);
                CREATE TRIGGER audit_branch BEFORE UPDATE OF branch ON thread_ui_state
                WHEN NEW.branch IS NOT OLD.branch
                BEGIN
                    INSERT INTO attempts VALUES(OLD.thread_id, NEW.branch, OLD.branch, OLD.worktree_path);
                    UPDATE thread_ui_state SET worktree_path=(SELECT worktree_path FROM thread_ui_state WHERE branch='feature')
                        WHERE thread_id=OLD.thread_id AND OLD.branch='t3/unify-converter-branches';
                    SELECT CASE WHEN OLD.branch='t3/unify-converter-branches' THEN RAISE(IGNORE) END;
                END;
                """;
            audit.ExecuteNonQuery();
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = current };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var order = new[] { generated, shared, current, root, other, archived };
            for (var i = 0; i < order.Length; i++)
                vm.Threads.Move(vm.Threads.IndexOf(vm.Threads.Single(t => t.ThreadId == order[i].ThreadId)), i);
            var details = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 460, Height = 720, Content = details };
            window.Show();
            window.Activate();
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "HEAD", "the linked checkout is detached");
            var before = store.ReadThreadUiStates();
            var service = typeof(MainWindowViewModel).GetField("_gitWorkspace", hidden)!;
            var original = service.GetValue(vm);
            var button = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)button.Flyout!;
            Require(Attempts().Count == 0, "detached HEAD never changes any branch labels");

            service.SetValue(vm, new GitWorkspaceService(new ProjectMachine(command: (at, executable, args, input, env, token) =>
                Task.FromResult((1, "", "")))));
            vm.RefreshThreadDetails();
            Wait(() => !vm.IsDetailsGitAvailable, "a missing current branch reaches the native unavailable state");
            Require(Attempts().Count == 0, "a null observation never changes branch metadata");
            service.SetValue(vm, original);
            vm.RefreshThreadDetails();
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "HEAD", "the real detached checkout is visible again");

            Git(linked, "switch", old);
            Observe(old, "union", () => Git(linked, "branch", "-m", "union"));
            Require(Git(linked, "branch", "--show-current") == "union" && Attempts().Count == 0,
                "a stale branch observation does not overwrite any row");

            Observe("union", "union");
            var states = store.ReadThreadUiStates();
            Require(states[shared.ThreadId] == (before[shared.ThreadId] with { Branch = "union" }),
                "the registered shared worktree peer must adopt union through its literal parent-directory alias");
            Require(Attempts().SequenceEqual(new[]
                {
                    (generated.ThreadId, "union", stale, linked),
                    (shared.ThreadId, "union", old, alias),
                    (archived.ThreadId, "union", old, linked)
                }), "only the three expected CAS tuples are attempted in snapshot order, despite the first conflict");
            Require(states[generated.ThreadId] == (before[generated.ThreadId] with { WorktreePath = sibling }) &&
                    states[archived.ThreadId] == (before[archived.ThreadId] with { Branch = "union" }) &&
                    new[] { current, root, other }.All(t => states[t.ThreadId] == before[t.ThreadId]),
                "the move wins, the archived row updates and current, root and other remain untouched");

            Git(linked, "branch", "-m", "later");
            Observe("later", "later", () =>
            {
                Directory.Delete(link);
                Directory.CreateSymbolicLink(link, alternate);
            });
            states = store.ReadThreadUiStates();
            Require(states[shared.ThreadId].Branch == "union" && states[shared.ThreadId].WorktreePath == alias &&
                    states[archived.ThreadId].Branch == "later" && states[current.ThreadId].Branch == "later" &&
                    states[generated.ThreadId].WorktreePath == sibling && states[generated.ThreadId].Branch == stale &&
                    !Attempts().Any(row => row.Item1 == shared.ThreadId && row.Item2 == "later"),
                "a redirected alias and a previously moved row are skipped without suppressing still-owned peers");

            List<(string, string, string, string)> Attempts()
            {
                using var command = db.CreateCommand();
                command.CommandText = "SELECT id, branch, prior, COALESCE(path,'') FROM attempts ORDER BY rowid;";
                using var reader = command.ExecuteReader();
                var entries = new List<(string, string, string, string)>();
                while (reader.Read()) entries.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
                return entries;
            }

            void Observe(string expected, string reread, Action? afterFirstRead = null)
            {
                var observed = new System.Collections.Concurrent.ConcurrentQueue<string>();
                var aliasCommand = 0;
                service.SetValue(vm, new GitWorkspaceService(new ProjectMachine(command: async (at, executable, args, input, env, token) =>
                {
                    if (at == alias || at == link)
                    {
                        Interlocked.Increment(ref aliasCommand);
                        return (1, "", "alias cannot be a Git working directory");
                    }
                    var result = await ProjectMachine.Local.RunAsync(at, executable, args, token, input, env);
                    if (at == linked && executable == "git" && result.ExitCode == 0 &&
                        args.SequenceEqual(new[] { "rev-parse", "--abbrev-ref", "HEAD" }))
                    {
                        // The stale snapshot is deliberately renamed before the confirming read.
                        var value = result.StdOut.TrimEnd('\r', '\n');
                        observed.Enqueue(value);
                        if (value == expected) Interlocked.Exchange(ref afterFirstRead, null)?.Invoke();
                    }
                    return result;
                })));
                try
                {
                    Press(button);
                    Wait(() => flyout.IsOpen && vm.DetailsBranchName == expected, "the native picker presents " + expected);
                    var reads = observed.ToArray();
                    Require(reads.Length >= 2 && reads[0] == expected && reads.Skip(1).All(value => value == reread),
                        $"expected {expected} then {reread} from the registered checkout; saw [{string.Join(", ", reads)}]");
                    Require(Volatile.Read(ref aliasCommand) == 0, "the alias is never a Git command target");
                    flyout.Hide();
                    Wait(() => !flyout.IsOpen, "the picker is closed before the next observation");
                }
                finally { service.SetValue(vm, original); }
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            store?.Dispose();
            Environment.SetEnvironmentVariable("GH_REPO", prior);
            temp.Delete(recursive: true);
        }

        static void Press(Button button)
        {
            Point point = default;
            Wait(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds is { Width: > 0, Height: > 0 } &&
                TopLevel.GetTopLevel(button) is { } host &&
                button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host) is { } target &&
                host.InputHitTest(point = target) is Visual hit && (button == hit || button.IsVisualAncestorOf(hit)),
                "the branch button owns its live pointer hit");
            var surface = TopLevel.GetTopLevel(button)!;
            surface.MouseMove(point);
            surface.MouseDown(point, MouseButton.Left);
            surface.MouseUp(point, MouseButton.Left);
            Pump(80);
        }

        string Git(string directory, params string[] args)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var command = new ProcessStartInfo("git") { WorkingDirectory = directory };
            foreach (var key in command.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                command.Environment.Remove(key);
            command.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            command.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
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
