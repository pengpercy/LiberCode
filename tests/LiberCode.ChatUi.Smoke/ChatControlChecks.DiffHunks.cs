using LiberCode.Core.Projects;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void DiffUntrackedFileCountLimit()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-diff-file-count-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        var previousGhRepo = Environment.GetEnvironmentVariable("GH_REPO");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Git("init", "-qb", "base");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "-c", $"core.hooksPath={Path.Combine(directory.FullName, ".no-hooks")}",
                "commit", "--allow-empty", "-qm", "fixture");
            var before = Git("rev-parse", "HEAD");
            var bulk = directory.CreateSubdirectory("many");
            for (var i = 0; i < 121; i++)
                File.WriteAllText(Path.Combine(bulk.FullName, $"file-{i:D3}.txt"), "change\n");

            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(workspace, directory.FullName) is null, "the disposable worktree is selected");
            var panel = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 640, Height = 690, Content = panel };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => !workspace.IsDiffLoading && workspace.InspectorDiffFiles.Count == 120,
                "the actual Diff panel displays its bounded file list");
            Require((workspace.InspectorWorkspaceStatus is
                    "已达到未跟踪文件的显示上限，部分文件未显示。" or
                    "The Diff preview reached its untracked file limit. Files shown are incomplete.") &&
                bulk.EnumerateFiles().Count() == 121 && workspace.DiffTotalAddedLabel == "+120",
                "The Changes panel explains that the untracked file limit makes the preview incomplete.");

            bulk.Delete(recursive: true);
            File.WriteAllText(Path.Combine(directory.FullName, "note.txt"), "one\ntwo\n");
            workspace.RefreshDiffFilesCommand.Execute(null);
            Wait(() => !workspace.IsDiffLoading && workspace.InspectorDiffFiles.Count == 1 &&
                workspace.InspectorDiffFiles[0].RelativePath == "note.txt",
                "Changes refreshes immediately when the oversized untracked set shrinks");
            Require(workspace.InspectorWorkspaceStatus.Length == 0 && workspace.DiffTotalAddedLabel == "+2" &&
                Git("rev-parse", "HEAD") == before,
                "the previously incomplete Changes preview recovers and reports the correct line count");
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("GH_REPO", previousGhRepo);
            directory.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(directory.FullName, "git", args, timeout.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file",
                    ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = "/dev/null" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> condition, string description)
        {
            var timer = Stopwatch.StartNew();
            while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(8)) Pump(10);
            Require(condition(), description);
        }
    }

    internal static void DiffHunks(bool oversizedUntracked = false, bool truncatedTracked = false, bool binaryNotice = false, bool hiddenRefresh = false, bool annotationEscape = false, bool escapeFromCancel = false)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        if (oversizedUntracked) DiffUntrackedFileCountLimit();
        const string noUpdates = "LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES";
        var previousUpdates = Environment.GetEnvironmentVariable(noUpdates);
        if (annotationEscape) Environment.SetEnvironmentVariable(noUpdates, "1");
        var sandbox = Directory.CreateTempSubdirectory("libercode-diff-hunks-ui-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var root = sandbox.FullName;
            Git("init", "-b", "fixture");
            root = Git("rev-parse", "--show-toplevel");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "user.name", "Fixture");
            Git("config", "commit.gpgsign", "false");
            var file = Path.Combine(root, binaryNotice ? "binary.dat" : "change[1].txt");
            var baseline = Enumerable.Range(1, 35).Select(i => $"Line {i}").ToArray();
            if (binaryNotice) File.WriteAllBytes(file, [0, 1, 0, 2]);
            else File.WriteAllText(file, string.Join('\n', baseline) + "\n");
            Git("add", "--", ".");
            Git("commit", "-m", "fixture");
            var before = Git("rev-parse", "HEAD");
            var edit = (string[])baseline.Clone();
            edit[3] = "not staged";
            edit[23] = "stage this";
            if (binaryNotice) File.WriteAllBytes(file, [0, 1, 0, 3]);
            else File.WriteAllText(file, string.Join('\n', edit) + "\n");
            if (truncatedTracked)
                File.AppendAllLines(file, Enumerable.Range(1, 280).Select(i => $"Extra line {i}"));
            if (oversizedUntracked)
            {
                File.WriteAllText(Path.Combine(root, "ordinary.txt"), "new\n");
                using var largest = File.Create(Path.Combine(root, "large.data"));
                largest.SetLength(257L * 1024 * 1024);
            }
            var originalIndex = File.ReadAllBytes(Path.Combine(root, ".git/index"));

            var engine = new InMemoryOrchestrationEngine();
            workspace = new MainWindowViewModel(engine);
            var added = AddLocalProjectFixture(workspace, root);
            Require(added is null && workspace.DraftProject is not null, "the disposable local project is selected");
            var project = workspace.DraftProject!;
            workspace.ActiveThread = engine.CreateThread(project.Id, project.Name, "Diff smoke", Selection);
            workspace.ComposerText = "Keep this draft unchanged";
            var host = annotationEscape ? new MainWindow { Width = 1240, Height = 780, DataContext = workspace } : null;
            if (annotationEscape)
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(workspace.Settings, null);
            var inspector = host is null ? new RightPanelTabs { DataContext = workspace } : host.FindControl<RightPanelTabs>("Inspector")!;
            window = host is not null ? host : new Window { Width = 640, Height = 690, Content = inspector };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Diff");
            if (oversizedUntracked)
            {
                Wait(() => !workspace.IsDiffLoading && workspace.InspectorDiffFiles.Count >= 2,
                    "tracked and ordinary untracked changes load in the native Diff panel");
                Require(workspace.InspectorDiffFiles.All(row => row.RelativePath != "large.data") &&
                    workspace.InspectorDiffFiles.Any(row => row.RelativePath == "ordinary.txt"),
                    "the actual diff does not show the oversized untracked file");
                var notice = workspace.InspectorWorkspaceStatus;
                Require(notice.Contains("256 MiB", StringComparison.Ordinal) && File.Exists(Path.Combine(root, "large.data")),
                    "visible notice explains the omission without touching the actual file");
                return;
            }
            Wait(() => workspace.InspectorDiffFiles.Count == 1, "the actual diff inspection loads the file");
            if (hiddenRefresh)
            {
                workspace.ToggleRightPanelCommand.Execute(null);
                Require(!workspace.IsRightPanelOpen, "the existing native Diff closes");
                File.WriteAllText(Path.Combine(root, "changed-while-hidden.txt"), "new local content\n");
                var loadedWhileHidden = false;
                void TrackHiddenLoad(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (e.PropertyName == nameof(workspace.IsDiffLoading) && workspace.IsDiffLoading)
                        loadedWhileHidden = true;
                }
                workspace.PropertyChanged += TrackHiddenLoad;
                try
                {
                    workspace.RefreshDiffFilesCommand.Execute(null);
                    Pump(650);
                }
                finally { workspace.PropertyChanged -= TrackHiddenLoad; }
                Require(!loadedWhileHidden && workspace.InspectorDiffFiles.All(row => row.RelativePath != "changed-while-hidden.txt"),
                    "a hidden native diff does not start or publish a workspace refresh");
                workspace.ToggleRightPanelCommand.Execute(null);
                Wait(() => workspace.IsRightPanelOpen && workspace.InspectorDiffFiles.Any(row =>
                    row.RelativePath == "changed-while-hidden.txt"), "revealing Diff loads edits made while it was hidden");
                return;
            }
            if (binaryNotice)
            {
                var row = workspace.InspectorDiffFiles.Single();
                Require(row.RelativePath == "binary.dat" && row.Lines.Count == 0 &&
                    row is { AddedLines: 0, RemovedLines: 0 }, "native binary entry keeps zero text statistics");
                Pump(100);
                var label = inspector.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text =>
                    text.IsEffectivelyVisible && (text.Text?.Contains("不显示文本差异", StringComparison.Ordinal) == true ||
                    text.Text?.Contains("No text diff", StringComparison.Ordinal) == true));
                Require(label is not null, "the binary file's native diff explicitly says there is no text diff");
                Require(!row.OffersUnstagedHunks, "the binary file does not offer text hunk staging");
                Require(File.ReadAllBytes(file).SequenceEqual(new byte[] { 0, 1, 0, 3 }),
                    "inspecting the binary file does not touch its bytes");
                return;
            }
            if (truncatedTracked)
            {
                var row = workspace.InspectorDiffFiles.Single();
                Require(row is { AddedLines: 282, RemovedLines: 2 } && row.Lines.Count == 250,
                    "the actual file row displays bounded patch lines but reports the complete counts");
                Require(row.Lines.Any(line => line.Source.Contains("Extra line 1", StringComparison.Ordinal)) &&
                    row.Lines.All(line => !line.Source.Contains("Extra line 280", StringComparison.Ordinal)),
                    "the actual preview includes early changes and stops before the tail");
                var label = inspector.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text =>
                    text.IsEffectivelyVisible && (text.Text?.Contains("显示的改动不完整", StringComparison.Ordinal) == true ||
                    text.Text?.Contains("Changes shown are incomplete", StringComparison.Ordinal) == true));
                Require(label is not null, "the native Diff shows an incomplete-preview notice for a capped patch");
                return;
            }

            ClickVisible(Control<Button>("OpenDiffHunksButton"));
            Wait(() => workspace.InspectorHunks?.Rows.Count == 2, "actual inspector opens two frozen unstaged hunks");
            Require(File.ReadAllBytes(Path.Combine(root, ".git/index")).SequenceEqual(originalIndex),
                "opening unstaged hunks is read-only");
            var rows = workspace.InspectorHunks!.Rows;
            var toggles = inspector.GetVisualDescendants().OfType<ToggleButton>()
                .Where(x => x is not CheckBox && x.DataContext is DiffHunkRow).ToArray();
            if (annotationEscape)
            {
                var invoker = toggles.Single(x => x.DataContext == rows[1]);
                ClickVisible(invoker);
                Wait(() => rows[1].IsReviewOpen, "the native invoker opens the exact hunk annotation editor");
                var note = Control<TextBox>("DiffHunkReviewNote", rows[1]);
                note.Text = "Discard only this note";
                Pump(100);
                var cancel = inspector.GetVisualDescendants().OfType<Button>().SingleOrDefault(
                    b => b.Name == "CancelDiffHunkReviewButton" && b.DataContext == rows[1]);
                var escapeOwner = escapeFromCancel ? (Control?)cancel ?? note : note;
                Require(escapeOwner.Focus(), "headless keyboard is focused in the annotation editor");
                Stroke(RawInputModifiers.Shift);
                Require(rows[1].IsReviewOpen && rows[1].Note == "Discard only this note" &&
                    workspace.IsRightPanelOpen, "modified Escape does not cancel a hunk annotation");
                Stroke();
                Wait(() => !rows[1].IsReviewOpen && invoker.IsFocused,
                    "plain Escape dismisses only the annotation and restores the same hunk invoker focus");
                if (escapeFromCancel) Require(cancel is not null, "the button variant used the real Cancel control");
                Require(rows[1].Note.Length == 0 && workspace.IsRightPanelOpen &&
                    workspace.ComposerText == "Keep this draft unchanged" && workspace.ActiveThread?.Turns.Count == 0,
                    "first Escape preserves the outer panel and unsent conversation draft");
                Stroke(RawInputModifiers.Shift);
                Require(workspace.IsRightPanelOpen, "modified Escape does not close the inspector");
                Stroke();
                Wait(() => !workspace.IsRightPanelOpen, "the next plain Escape closes the focused inspector");
                Require(File.ReadAllBytes(Path.Combine(root, ".git/index")).SequenceEqual(originalIndex) &&
                    Git("rev-parse", "HEAD") == before && File.ReadAllText(file) == string.Join('\n', edit) + "\n",
                    "cancellation does not change the index, head or working file");
                return;

                void Stroke(RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    window.KeyPress(Key.Escape, modifiers, PhysicalKey.Escape, null);
                    window.KeyRelease(Key.Escape, modifiers, PhysicalKey.Escape, null);
                }
            }

            ClickVisible(toggles.Single(x => x.DataContext == rows[1]));
            Wait(() => rows[1].IsReviewOpen, "actual review control opens the per-hunk editor");
            var review = Control<TextBox>("DiffHunkReviewNote", rows[1]);
            review.Text = "Check this range";
            Pump(100);
            ClickVisible(Control<Button>("AddDiffHunkReviewButton", rows[1]));
            Wait(() => workspace.ComposerText.Contains("Check this range", StringComparison.Ordinal), "local note is added to the existing draft");
            Require(workspace.ComposerText.StartsWith("Keep this draft unchanged", StringComparison.Ordinal) &&
                workspace.ComposerText.Contains("change[1].txt", StringComparison.Ordinal) &&
                workspace.ComposerText.Contains(rows[1].Header, StringComparison.Ordinal) && workspace.ActiveThread?.Turns.Count == 0,
                "review preserves draft and ties it to the exact file/range without sending");
            Require(File.ReadAllBytes(Path.Combine(root, ".git/index")).SequenceEqual(originalIndex),
                "local review cannot change the index");

            ClickVisible(Control<CheckBox>("DiffHunkCheckbox", rows[1]));
            Wait(() => rows[1].IsSelected && !rows[0].IsSelected, "only the clicked range is selected");
            File.AppendAllText(file, "external edit\n");
            ClickVisible(Control<Button>("StageDiffHunksButton"));
            Wait(() => workspace.InspectorHunks is null && (workspace.DiffHunkFeedback.Contains("已变化", StringComparison.Ordinal) ||
                workspace.DiffHunkFeedback.Contains("has changed", StringComparison.Ordinal)), "the actual stale action reports the changed patch");
            Require(File.ReadAllBytes(Path.Combine(root, ".git/index")).SequenceEqual(originalIndex),
                "stale staging did not write anything");

            File.WriteAllText(file, string.Join('\n', edit) + "\n");
            ClickVisible(Control<Button>("OpenDiffHunksButton"));
            Wait(() => workspace.InspectorHunks?.Rows.Count == 2, "the user can reopen fresh hunks");
            rows = workspace.InspectorHunks!.Rows;
            ClickVisible(Control<CheckBox>("DiffHunkCheckbox", rows[1]));
            ClickVisible(Control<Button>("StageDiffHunksButton"));
            Wait(() => workspace.InspectorHunks is null && workspace.DiffHunkFeedback.Length > 0, "staging closes the confirmed snapshot");
            baseline[23] = edit[23];
            Require(Git("show", ":change[1].txt") == string.Join('\n', baseline) && Git("rev-parse", "HEAD") == before &&
                File.ReadAllText(file) == string.Join('\n', edit) + "\n",
                "the actual button stages only the selected hunk, preserving HEAD and the working tree");

            var classified = new (string Relative, ChangedFileKind Kind)[]
            {
                ("src/contest.py", ChangedFileKind.Code),
                ("test/fixtures/pr.json", ChangedFileKind.Mocks),
                ("src/MockTransport.ts", ChangedFileKind.Mocks),
                ("pnpm-lock.yaml", ChangedFileKind.Generated),
                ("convex/_generated/api.d.ts", ChangedFileKind.Generated),
                ("src/agent.eval.ts", ChangedFileKind.Tests),
                ("__mocks__/Button.stories.tsx", ChangedFileKind.Mocks),
                ("README.md", ChangedFileKind.Docs),
            };
            var stagedIndex = File.ReadAllBytes(Path.Combine(root, ".git/index"));
            foreach (var item in classified)
            {
                var path = Path.Combine(root, item.Relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "fixture\n");
            }
            workspace.RefreshDiffFilesCommand.Execute(null);
            Wait(() => workspace.InspectorDiffFiles.Count == classified.Length + 1 &&
                inspector.GetVisualDescendants().OfType<StackPanel>().Count(x => x.Name == "DiffChangeFileRow") == classified.Length + 1,
                "the actual diff loads all classified files");
            var toggle = Control<ToggleButton>("HideDiffTestFilesToggle");
            var total = (workspace.DiffTotalAddedLabel, workspace.DiffTotalRemovedLabel);
            ClickTestFileToggle();
            Wait(() => workspace.HideDiffTestFiles && workspace.InspectorDiffFiles.Count(row => !row.IsShown) == 4,
                "the actual T3-style toggle hides exactly test and mock rows");
            foreach (var item in classified)
            {
                var row = workspace.InspectorDiffFiles.Single(entry => entry.RelativePath == item.Relative);
                var visual = Control<StackPanel>("DiffChangeFileRow", row);
                Require(row.ChangeKind == item.Kind && visual.IsVisible == (item.Kind is not (ChangedFileKind.Tests or ChangedFileKind.Mocks)),
                    "the actual diff classification and filter agree with T3 for " + item.Relative);
            }
            Require(total == (workspace.DiffTotalAddedLabel, workspace.DiffTotalRemovedLabel),
                "filtering leaves the full diff totals unchanged");
            ClickTestFileToggle();
            Wait(() => !workspace.HideDiffTestFiles && workspace.InspectorDiffFiles.All(row => row.IsShown),
                "the actual toggle restores the complete diff");
            Require(Git("rev-parse", "HEAD") == before && File.ReadAllBytes(Path.Combine(root, ".git/index")).SequenceEqual(stagedIndex),
                "classification and refresh do not write Git state");

            Console.WriteLine("Diff inspector: actual file entry, exact hunk review note, selection and index-only stage.");

            void ClickTestFileToggle()
            {
                var hit = Center(toggle, window!);
                window!.MouseMove(hit);
                window.MouseDown(hit, MouseButton.Left);
                window.MouseUp(hit, MouseButton.Left);
                Pump(110);
            }

            T Control<T>(string name, object? context = null) where T : Control
            {
                Pump(80);
                return inspector.GetVisualDescendants().OfType<T>()
                    .Single(x => x.Name == name && (context is null || x.DataContext == context));
            }

            void ClickVisible(Button target)
            {
                target.BringIntoView();
                Pump(100);
                Click(window!, target, settleMs: 0);
            }

            string Git(params string[] args)
            {
                var start = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                    start.Environment.Remove(key);
                start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
                start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
                foreach (var arg in args) start.ArgumentList.Add(arg);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var process = Process.Start(start)!;
                var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var error = process.StandardError.ReadToEndAsync(timeout.Token);
                process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
                Require(process.ExitCode == 0, "disposable Git command succeeded: " + error.GetAwaiter().GetResult());
                return output.GetAwaiter().GetResult().TrimEnd('\r', '\n');
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable(noUpdates, previousUpdates);
            sandbox.Delete(recursive: true);
        }

        static void Wait(Func<bool> ready, string failure)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!ready() && stopwatch.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(ready(), failure);
            Pump(70);
        }
    }
}
