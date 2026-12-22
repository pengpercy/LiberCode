using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTrackedChangesBeforeUntracked(bool exerciseRename = false)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var fixture = Directory.CreateTempSubdirectory("libercode-tracked-diff-gate-");
        var repo = Directory.CreateDirectory(Path.Combine(fixture.FullName, "source"));
        var bin = Directory.CreateDirectory(Path.Combine(fixture.FullName, "bin"));
        var entered = Path.Combine(fixture.FullName, "entered");
        var release = Path.Combine(fixture.FullName, "release");
        const string queryEnv = "LIBERCODE_FIXTURE_DIFF_UNTRACKED_ENTERED";
        const string releaseEnv = "LIBERCODE_FIXTURE_DIFF_UNTRACKED_RELEASE";
        var path = Environment.GetEnvironmentVariable("PATH");
        var originalEntered = Environment.GetEnvironmentVariable(queryEnv);
        var originalRelease = Environment.GetEnvironmentVariable(releaseEnv);
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "local");
            var readme = Path.Combine(repo.FullName, "README.md");
            File.WriteAllText(readme, "original\n");
            const string content = "line 1\nline 2\nline 3\nline 4\n";
            var source = Path.Combine(repo.FullName, "origin.txt");
            var destination = Path.Combine(repo.FullName, "renamed.txt");
            if (exerciseRename) File.WriteAllText(source, content);
            Git("add", "--", ".");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c",
                "commit.gpgsign=false", "commit", "-qm", "fixture");
            File.WriteAllText(readme, "changed\n");
            File.WriteAllText(Path.Combine(repo.FullName, "new.txt"), "untracked\n");
            var index = Path.Combine(repo.FullName, ".git", "index");
            var staged = File.ReadAllBytes(index);
            var shim = Path.Combine(bin.FullName, "git");
            File.WriteAllText(shim, """
                #!/bin/sh
                if [ "$#" -eq 4 ] && [ "$1" = ls-files ] && [ "$2" = --others ] && [ "$3" = --exclude-standard ] && [ "$4" = -z ]; then
                    printf '%s\n' "$$" >> "$LIBERCODE_FIXTURE_DIFF_UNTRACKED_ENTERED"
                    while [ ! -f "$LIBERCODE_FIXTURE_DIFF_UNTRACKED_RELEASE" ]; do /bin/sleep 0.02; done
                    if [ "$(/bin/cat "$LIBERCODE_FIXTURE_DIFF_UNTRACKED_RELEASE")" = "fail" ]; then exit 1; fi
                fi
                export GIT_ALLOW_PROTOCOL=file GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
                exec /usr/bin/git "$@"
                """ + Environment.NewLine);
            File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var engine = new InMemoryOrchestrationEngine();
            workspace = new MainWindowViewModel(engine);
            Require(AddLocalProjectFixture(workspace, repo.FullName) is null, "the local-only repository is selected");
            var view = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 720, Height = 540, Content = view };
            window.Show();
            Pump(180);
            Environment.SetEnvironmentVariable("PATH", bin.FullName + Path.PathSeparator + path);
            Environment.SetEnvironmentVariable(queryEnv, entered);
            Environment.SetEnvironmentVariable(releaseEnv, release);
            workspace.SelectInspectorTabCommand.Execute("Diff");

            var pid = 0;
            Wait(() => File.Exists(entered) && int.TryParse(File.ReadLines(entered).FirstOrDefault(), out pid) && Alive(pid),
                "the Changes panel has started actual held untracked discovery");
            Wait(() => VisibleRow("README.md") is not null,
                "tracked README appears in native Changes before held untracked discovery finishes", 3200);
            var toggle = VisibleRow("README.md")!.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Command == workspace.ToggleDiffFileExpandedCommand);
            if (VisiblePatch("README.md", "changed")) Click(window, toggle);
            Click(window, toggle);
            Wait(() => VisiblePatch("README.md", "changed"), "native expanded tracked README shows the new line pre-release");
            Require(Alive(pid) && !File.Exists(release) && VisibleRow("new.txt") is null && Scanning() &&
                File.ReadAllLines(entered).Length == 1,
                "an explicit incomplete scan is shown and there has been exactly one real untracked query");
            Require(UnknownTotals(),
                "native provisional Changes totals red: a held real untracked scan cannot present tracked-only counts as final");
            var whitespace = view.FindControl<ToggleButton>("IgnoreDiffWhitespaceToggle")!;
            Click(window, whitespace);
            Require(whitespace.IsChecked == true && Scanning() && UnknownTotals() && Alive(pid),
                "changing the actual whitespace presentation does not turn an incomplete scan into known totals");
            Click(window, whitespace);
            Require(whitespace.IsChecked == false && Scanning() && UnknownTotals(),
                "the exact scan stays provisional in both whitespace modes");
            File.WriteAllText(release, "complete owned scan");
            Wait(() => VisibleRow("new.txt") is not null && !Scanning(),
                "the same discovery completes with the untracked row and clears its status");
            Require(VisiblePatch("README.md", "changed") && File.ReadAllBytes(index).SequenceEqual(staged) &&
                File.ReadAllLines(entered).Length == 1, "finishing preserves the expanded README and the actual Git index");
            Wait(() => workspace.DiffTotalAddedLabel == "+2" && workspace.DiffTotalRemovedLabel == "-1",
                "the completed real scan publishes exact totals from tracked and untracked changes");

            var original = (DiffFileGroupViewModel)VisibleRow("new.txt")!.DataContext!;
            var expandUntracked = VisibleRow("new.txt")!.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Command == workspace.ToggleDiffFileExpandedCommand);
            if (!original.IsExpanded) Click(window, expandUntracked);
            Wait(() => VisiblePatch("new.txt", "untracked"), "the actual untracked patch is expanded before refreshing");

            StartHeldRefresh();
            workspace.ToggleDiffFileExpandedCommand.Execute(original);
            Require(original.IsExpanded && !workspace.InspectorDiffFiles.Contains(original),
                "a dormant row is not interactive during incomplete discovery");
            File.WriteAllText(release, "complete the second owned scan");
            Wait(() => VisiblePatch("new.txt", "untracked") && !Scanning(),
                "the final refresh restores the expanded untracked row");
            Require(ReferenceEquals(VisibleRow("new.txt")!.DataContext, original),
                "the same untracked row identity survives a tracked-only provisional frame");

            StartHeldRefresh();
            var untracked = Path.Combine(repo.FullName, "new.txt");
            File.Delete(untracked);
            File.WriteAllText(release, "complete a definitive deletion");
            Wait(() => !workspace.IsDiffLoading && !Scanning() && VisibleRow("new.txt") is null,
                "the completed scan confirms the file was removed");
            File.WriteAllText(untracked, "untracked\n");
            workspace.RefreshDiffFilesCommand.Execute(null);
            Wait(() => !workspace.IsDiffLoading && !Scanning() && VisibleRow("new.txt") is not null,
                "a later scan finds the newly created file");
            Require(!ReferenceEquals(VisibleRow("new.txt")!.DataContext, original) &&
                File.ReadAllBytes(index).SequenceEqual(staged),
                "a definitive absence drops the old row identity and does not alter the Git index");

            if (exerciseRename)
            {
                File.Move(source, destination); // Git index still tracks origin.txt, not renamed.txt.
                StartHeldRefresh();
                Wait(() => VisibleRow("origin.txt")?.DataContext is DiffFileGroupViewModel { Status: "D" } &&
                    VisibleRow("renamed.txt") is null && Scanning(),
                    "the provisional native frame shows the tracked deletion but not the unscanned destination");
                var trackedRow = (DiffFileGroupViewModel)VisibleRow("README.md")!.DataContext!;
                File.WriteAllText(release, "finish the same split preview");
                Wait(() => !workspace.IsDiffLoading && !Scanning() && VisibleRow("renamed.txt") is not null,
                    "the same native Changes request receives the completed preview");
                var rename = VisibleRow("renamed.txt");
                Require(rename?.DataContext is DiffFileGroupViewModel { Status: "R", PreviousPath: "origin.txt",
                    DisplayPath: "origin.txt → renamed.txt" } && VisibleRow("origin.txt") is null,
                    "native Changes must replace the provisional deletion and untracked addition with one exact unstaged rename");
                Require(ReferenceEquals(VisibleRow("README.md")!.DataContext, trackedRow) &&
                    VisiblePatch("README.md", "changed") && File.ReadAllBytes(index).SequenceEqual(staged) &&
                    File.ReadAllText(destination) == content && !File.Exists(source) &&
                    !File.Exists(Path.Combine(repo.FullName, ".git", "FETCH_HEAD")),
                    "the completed rename retains the unrelated expanded row, original index and disk, without fetching");
                Console.WriteLine("Workspace diff completion: exact unstaged rename replaced its own provisional deletion.");
            }

            if (!exerciseRename)
            {
                // The fixture scoping variables and shim affect only this private checkout.
                var stagedEntries = Git("ls-files", "--stage");
                File.WriteAllText(readme, "original\n");
                File.Delete(release);
                File.Delete(entered);
                workspace.RefreshDiffFilesCommand.Execute(null);
                Wait(() => File.Exists(entered) && int.TryParse(File.ReadLines(entered).FirstOrDefault(), out pid) &&
                    Alive(pid) && Scanning() && VisibleRow("README.md") is null && VisibleRow("new.txt") is null,
                    "the held untracked-only scan has no visible tracked subtotal");
                Require(UnknownTotals(), "no tracked rows does not mean the untracked-only workspace is clean");
                var failedRelease = release + ".next";
                File.WriteAllText(failedRelease, "fail");
                File.Move(failedRelease, release, overwrite: true);
                Wait(() => !workspace.IsDiffLoading && view.GetVisualDescendants().OfType<TextBlock>().Any(status =>
                    status.IsEffectivelyVisible && status.Text is "未能完成未跟踪文件扫描。" or "Untracked file discovery did not finish."),
                    "the private Git process fails after an authoritative tracked-only frame");
                Require(UnknownTotals(),
                    $"a failed untracked scan never presents a false +0/-0: {workspace.DiffTotalAddedLabel}/{workspace.DiffTotalRemovedLabel}");
                Require(Git("ls-files", "--stage") == stagedEntries,
                    "the failed scan preserves the authoritative staged index entries; Git may refresh stat cache bytes");
                File.WriteAllText(release, "recover");
                workspace.RefreshDiffFilesCommand.Execute(null);
                Wait(() => !workspace.IsDiffLoading && !Scanning() && VisibleRow("new.txt") is not null &&
                    workspace.DiffTotalAddedLabel == "+1" && workspace.DiffTotalRemovedLabel == "-0",
                    "a real later successful scan resolves the previously unknown totals");
            }

            bool UnknownTotals() => workspace.DiffTotalAddedLabel == "—" &&
                workspace.DiffTotalRemovedLabel.Length == 0 &&
                view.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.IsEffectivelyVisible && label.Text == "—" && label.Classes.Contains("mono"));

            void StartHeldRefresh()
            {
                File.Delete(release);
                File.Delete(entered);
                workspace.RefreshDiffFilesCommand.Execute(null);
                Wait(() => File.Exists(entered) && int.TryParse(File.ReadLines(entered).FirstOrDefault(), out pid) &&
                    Alive(pid) && Scanning() && VisibleRow("README.md") is not null && VisibleRow("new.txt") is null,
                    "a new real untracked scan is held while only tracked rows are visible");
            }

            StackPanel? VisibleRow(string name) => view.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(row =>
                row.Name == "DiffChangeFileRow" && row.IsEffectivelyVisible &&
                row.DataContext is DiffFileGroupViewModel item && item.RelativePath == name);
            bool VisiblePatch(string name, string expected) => VisibleRow(name)?.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Any(line => line.IsEffectivelyVisible && line.Text == expected) == true;
            bool Scanning() => view.GetVisualDescendants().OfType<TextBlock>().Any(status => status.IsEffectivelyVisible &&
                status.Text is "未跟踪文件仍在扫描。" or "Still scanning untracked files.");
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

        string Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo.FullName, "/usr/bin/git", args, timeout.Token, environment:
                new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_GLOBAL"] = "/dev/null",
                    ["GIT_CONFIG_NOSYSTEM"] = "1" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "the file-only Git fixture was prepared");
            return result.StdOut;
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
