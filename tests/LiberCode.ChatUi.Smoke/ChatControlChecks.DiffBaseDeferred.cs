using LiberCode.Core.Git;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void DiffBaseDeferred()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var fixture = Directory.CreateTempSubdirectory("libercode-diff-ref-gate-");
        var repo = Directory.CreateDirectory(Path.Combine(fixture.FullName, "source"));
        var bin = Directory.CreateDirectory(Path.Combine(fixture.FullName, "bin"));
        var entered = Path.Combine(fixture.FullName, "entered");
        var release = Path.Combine(fixture.FullName, "release");
        const string queryEnv = "LIBERCODE_FIXTURE_DIFF_REF_ENTERED";
        const string releaseEnv = "LIBERCODE_FIXTURE_DIFF_REF_RELEASE";
        var path = Environment.GetEnvironmentVariable("PATH");
        var originalEntered = Environment.GetEnvironmentVariable(queryEnv);
        var originalRelease = Environment.GetEnvironmentVariable(releaseEnv);
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "local");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c",
                "commit.gpgsign=false", "commit", "-qm", "fixture", "--allow-empty");
            Git("update-ref", "refs/remotes/origin/sample", "HEAD");
            File.WriteAllText(Path.Combine(repo.FullName, "working.txt"), "local update");
            var shim = Path.Combine(bin.FullName, "git");
            File.WriteAllText(shim, """
                #!/bin/sh
                if [ "$1" = "for-each-ref" ] && [ "$2" = '--format=%(refname)%09%(symref)' ]; then
                    printf '%s\n' "$$" > "$LIBERCODE_FIXTURE_DIFF_REF_ENTERED"
                    while [ ! -f "$LIBERCODE_FIXTURE_DIFF_REF_RELEASE" ]; do /bin/sleep 0.02; done
                fi
                export GIT_ALLOW_PROTOCOL=file GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
                exec /usr/bin/git "$@"
                """ + Environment.NewLine);
            File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("PATH", bin.FullName + Path.PathSeparator + path);
            Environment.SetEnvironmentVariable(queryEnv, entered);
            Environment.SetEnvironmentVariable(releaseEnv, release);

            var engine = new InMemoryOrchestrationEngine();
            workspace = new MainWindowViewModel(engine);
            Require(AddLocalProjectFixture(workspace, repo.FullName) is null, "the local-only repository is selected");
            var view = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 720, Height = 540, Content = view };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => workspace.InspectorDiffFiles.Any(row => row.RelativePath == "working.txt"),
                "the diff finishes before any comparison choices are needed");
            Require(!File.Exists(entered), "merely showing changes does not read local or remote refs");
            var button = view.FindControl<Button>("DiffCompareTargetButton")!;
            var flyout = (Flyout)button.Flyout!;
            var panel = (StackPanel)flyout.Content!;
            var search = panel.Children.OfType<TextBox>().Single();
            var choices = (ItemsControl)panel.Children.OfType<ScrollViewer>().Single().Content!;
            flyout.ShowAt(button);
            int pid = 0;
            Wait(() => File.Exists(entered) && int.TryParse(File.ReadAllText(entered), out pid), "the opened picker starts its branch read");
            var status = panel.Children.OfType<TextBlock>()
                .SingleOrDefault(control => control.Name == "DiffComparePickerStatus");
            Require(status is { IsVisible: true, Text: "正在读取 Git 引用…" or "Reading Git refs…" },
                "Open comparison picker indicates its pending local ref read.");
            flyout.Hide();
            Wait(() => !Alive(pid), "closing the picker cancels the local Git process before its ordinary timeout", 2000);

            File.WriteAllText(release, "ready");
            flyout.ShowAt(button);
            Wait(() => choices.Items.Count == 4 && choices.Items.Cast<object>().Any(choice =>
                choice.ToString()!.Contains("origin/sample", StringComparison.Ordinal)) &&
                choices.Items.Cast<GitDiffBaseReference>().Any(choice => choice.FullName is null &&
                    choice.Label is "自动（仓库默认）" or "Automatic (repository default)") &&
                choices.Items.Cast<GitDiffBaseReference>().Any(choice => choice is { FullName: null, Label: "HEAD" }),
                "after reopening, fresh refs, explicit HEAD and separate Automatic are shown");
            Require(status?.IsVisible == false, "finishing the active read clears the progress hint");
            search.Text = "not-a-branch";
            Wait(() => choices.Items.Count == 0 &&
                status is { IsVisible: true, Text: "没有匹配的 Git 引用。" or "No matching Git refs." }, "a finished empty search has a distinct message");
            flyout.Hide();

            var project = workspace.DraftProject!;
            var first = engine.CreateThread(project.Id, project.Name, "First real checkout scope", Selection);
            var next = engine.CreateThread(project.Id, project.Name, "Second real checkout scope", Selection);
            workspace.ActiveThread = first;
            if (!workspace.IsDiffTab) workspace.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => workspace.IsRightPanelOpen && workspace.IsDiffTab, "the first real thread owns Changes");
            File.Delete(release);
            File.Delete(entered);
            pid = 0;
            flyout.ShowAt(button);
            Wait(() => File.Exists(entered) && int.TryParse(File.ReadAllText(entered), out pid) && Alive(pid),
                "the comparison ref read has started for the first conversation");
            workspace.ActiveThread = next;
            Wait(() => !Alive(pid), "A local comparison ref query stops when its owning conversation is replaced.", 2000);
            Require(!flyout.IsOpen, "the stale comparison popup is no longer open in the new conversation");
            File.WriteAllText(release, "allow fresh ref scan");
            flyout.ShowAt(button);
            Wait(() => choices.Items.Count == 4, "the next thread opens a freshly scoped comparison picker");
            flyout.Hide();
        }
        finally
        {
            File.WriteAllText(release, "release remaining disposable work");
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("PATH", path);
            Environment.SetEnvironmentVariable(queryEnv, originalEntered);
            Environment.SetEnvironmentVariable(releaseEnv, originalRelease);
            fixture.Delete(recursive: true);
        }

        void Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo.FullName, "/usr/bin/git", args, timeout.Token, environment:
                new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_GLOBAL"] = "/dev/null",
                    ["GIT_CONFIG_NOSYSTEM"] = "1" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "the file-only Git fixture was prepared");
        }

        static bool Alive(int pid)
        {
            try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
            catch (ArgumentException) { return false; }
        }

        static void Wait(Func<bool> condition, string description, int milliseconds = 8000)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!condition() && stopwatch.ElapsedMilliseconds < milliseconds) Pump(10);
            Require(condition(), description);
        }
    }
}
