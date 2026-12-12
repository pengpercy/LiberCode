using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLocalPullRequestDraftPreview()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/git") || !File.Exists("/bin/sh"))
            throw new PlatformNotSupportedException("Requires this opt-in Linux isolated Git fixture.");
        const string template = ".github/pull_request_template.md", baseRef = "refs/remotes/upstream/release";
        const string originRef = "refs/remotes/origin/release", key = "branch.feature.t3-merge-base-ref";
        var fixture = Directory.CreateTempSubdirectory("libercode-native-local-pr-preview-");
        var checkout = Path.Combine(fixture.FullName, "checkout");
        var linked = Path.Combine(fixture.FullName, "linked");
        var bin = fixture.CreateSubdirectory("bin").FullName;
        var log = Path.Combine(fixture.FullName, "unexpected-git-action");
        const string trace = "LIBERCODE_FIXTURE_LOCAL_PR_FORBIDDEN";
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        var oldTrace = Environment.GetEnvironmentVariable(trace);
        var env = new Dictionary<string, string>
        {
            ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_CONFIG_GLOBAL"] = "/dev/null",
            ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_TERMINAL_PROMPT"] = "0"
        };
        MainWindowViewModel? workspace = null;
        Window? owner = null;
        try
        {
            Git(fixture.FullName, "init", "-qb", "main", checkout);
            Directory.CreateDirectory(Path.Combine(checkout, ".github"));
            Write(checkout, template, "ORIGIN-FIXTURE-TEMPLATE\n");
            Write(checkout, "readme.txt", "ORIGIN-FIXTURE-BASE\n");
            Commit(checkout, "other release history");
            var origin = Git(checkout, "rev-parse", "HEAD");
            Git(checkout, "update-ref", originRef, origin);
            Write(checkout, template, "UPSTREAM-FIXTURE-TEMPLATE\n");
            Write(checkout, "readme.txt", "UPSTREAM-FIXTURE-BASE\n");
            Commit(checkout, "selected base history");
            var basis = Git(checkout, "rev-parse", "HEAD");
            Git(checkout, "update-ref", baseRef, basis);
            Git(checkout, "worktree", "add", "-qb", "feature", linked);
            Git(linked, "config", "--local", key, baseRef);
            Write(linked, "readme.txt", "LINKED-FIXTURE-COMMITTED\n");
            Commit(linked, "exact linked feature summary");
            var head = Git(linked, "rev-parse", "HEAD");
            Write(linked, "readme.txt", "LINKED-FIXTURE-DIRTY\n");
            Write(linked, template, "DIRTY-FIXTURE-TEMPLATE\n");
            Write(linked, "untracked.txt", "UNTRACKED-FIXTURE\n");
            Write(linked, "staged.txt", "STAGED-FIXTURE\n");
            Git(linked, "add", "--", "staged.txt");
            var index = Git(linked, "rev-parse", "--path-format=absolute", "--git-path", "index");
            var indexBytes = File.ReadAllBytes(index);
            var dirty = Git(linked, "status", "--porcelain=v1");
            var refs = Git(linked, "show-ref");
            Require(Git(linked, "remote") == "" && dirty.Contains("staged.txt", StringComparison.Ordinal) &&
                Git(checkout, "rev-parse", "--path-format=absolute", "--git-common-dir") ==
                Git(linked, "rev-parse", "--path-format=absolute", "--git-common-dir"),
                "the owned linked checkout has real dirty state, two cached refs, and no remote URLs");

            Shim("git", """
                #!/bin/sh
                for arg in "$@"; do
                    case "$arg" in fetch|pull|push|merge|rebase|checkout|switch|commit|reset)
                        printf '%s\n' "$arg" >> "$LIBERCODE_FIXTURE_LOCAL_PR_FORBIDDEN"; exit 91;;
                    esac
                done
                export GIT_ALLOW_PROTOCOL='' GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1 GIT_OPTIONAL_LOCKS=0 GIT_TERMINAL_PROMPT=0
                exec /usr/bin/git "$@"
                """);
            Shim("gh", """
                #!/bin/sh
                printf 'gh\n' >> "$LIBERCODE_FIXTURE_LOCAL_PR_FORBIDDEN"
                exit 92
                """);
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + oldPath);
            Environment.SetEnvironmentVariable(trace, log);
            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, linked) is null, "the disposable linked worktree can be admitted as the real project");
            var details = new ThreadDetails { DataContext = vm };
            var window = owner = new Window { Width = 920, Height = 790, Content = details };
            window.Show();
            vm.IsThreadDetailsOpen = true;
            vm.RefreshThreadDetails();
            Await(() => vm.DraftProject?.Location == linked && vm.IsDetailsGitAvailable && vm.DetailsBranchName == "feature",
                "the actual Thread Details recognizes the exact linked feature worktree before checking the operation");
            var gitActions = details.FindControl<Button>("GitActionsDropdownButton")!;
            Click(window, gitActions);
            var flyout = (Flyout)gitActions.Flyout!;
            Await(() => flyout.IsOpen, "the real Thread Details Git actions menu opens on the valid worktree");
            var preview = ((StackPanel)flyout.Content!).Children.OfType<Button>()
                .SingleOrDefault(button => button.Name == "DetailsPreviewPullRequestDraftButton");
            Require(preview is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "the native Git actions on this valid linked worktree expose a separate close-only local pull-request draft preview");
            var action = preview!;
            var host = TopLevel.GetTopLevel(action)!;
            var point = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), host)!.Value;
            host.MouseMove(point);
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            Window? dialog = null;
            Await(() => (dialog = window.OwnedWindows.SingleOrDefault(x => x.IsVisible && x.Name == "LocalPullRequestDraftPreview")) is not null,
                "the actual preview action opens its read-only owned dialog without publish preconditions");
            var shown = dialog!;
            Require(Field("Base") == baseRef + "\n" + basis && Field("Head") == head &&
                Field("Commits") == "exact linked feature summary" && Field("Files") == "readme.txt" &&
                Field("Template").TrimEnd('\r', '\n') == "UPSTREAM-FIXTURE-TEMPLATE",
                "the real preview displays the configured upstream ref/object, exact linked head, committed-only summary/files, and base template");
            var patch = Field("Patch");
            Require(patch.Contains("-UPSTREAM-FIXTURE-BASE", StringComparison.Ordinal) &&
                patch.Contains("+LINKED-FIXTURE-COMMITTED", StringComparison.Ordinal) &&
                new[] { "ORIGIN-FIXTURE", "DIRTY", "STAGED", "UNTRACKED" }.All(s => !patch.Contains(s, StringComparison.Ordinal)),
                "the rendered commit patch excludes other refs and all working/index-only changes");
            var visibleActions = shown.GetVisualDescendants().OfType<Button>().Where(x => x.GetType() == typeof(Button) && x.IsEffectivelyVisible).ToArray();
            Require(visibleActions is [var close] && close.Classes.Contains("localPullRequestDraftClose"),
                "the actual preview offers Close only, not a push, publish or PR creation action");
            Click(shown, visibleActions.Single());
            Await(() => !shown.IsVisible, "the actual Close button dismisses the local preview");
            Require(!File.Exists(log) && Git(linked, "rev-parse", "HEAD") == head && Git(checkout, "rev-parse", "HEAD") == basis &&
                Git(linked, "show-ref") == refs && Git(linked, "config", "--get", key) == baseRef &&
                Git(linked, "status", "--porcelain=v1") == dirty && File.ReadAllBytes(index).SequenceEqual(indexBytes),
                "opening and closing the native preview does not fetch, publish, modify refs/index or alter the dirty worktree");

            string Field(string suffix) => shown.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Single(x => x.Name == "LocalPullRequestDraft" + suffix).Text ?? "";
        }
        finally
        {
            if (owner is not null)
            {
                foreach (var child in owner.OwnedWindows.ToArray()) child.Close();
                owner.Close();
            }
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Environment.SetEnvironmentVariable(trace, oldTrace);
            fixture.Delete(recursive: true);
        }

        void Shim(string executable, string body)
        {
            var destination = Path.Combine(bin, executable);
            File.WriteAllText(destination, body.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        static void Write(string directory, string file, string body) => File.WriteAllText(Path.Combine(directory, file), body);
        void Commit(string directory, string title)
        {
            Git(directory, "add", "--", ".");
            Git(directory, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false", "commit", "-qm", title);
        }
        string Git(string directory, params string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var work = Task.Run(() => ProjectMachine.Local.RunAsync(directory, "/usr/bin/git", args, timeout.Token, environment: env));
            Await(() => work.IsCompleted, "the isolated Git fixture command completed");
            var result = work.GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "isolated Git fixture: " + string.Join(' ', args) + " / " + result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
        static void Await(Func<bool> predicate, string reason)
        {
            var clock = Stopwatch.StartNew();
            while (!predicate() && clock.ElapsedMilliseconds < 9500) Pump(15);
            Require(predicate(), reason);
        }
    }
}
