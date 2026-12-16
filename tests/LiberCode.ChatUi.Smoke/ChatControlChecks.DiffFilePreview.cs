using LiberCode.Core.Git;
using Avalonia.Input.Platform;
using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void DiffFilePreview()
    {
        var sandbox = Directory.CreateTempSubdirectory("libercode-diff-preview-");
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
            var nested = Directory.CreateDirectory(Path.Combine(root, "frontend")).FullName;
            var tracked = Path.Combine(nested, "Dockerfile");
            var untracked = Path.Combine(nested, "notes.txt");
            var otherPaths = new[] { "backend/notes.txt", "frontend-copy/index.txt", "notes.txt" };
            foreach (var relative in otherPaths)
            {
                var other = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(other)!);
                File.WriteAllText(other, "unchanged\n");
            }
            const string oldRelative = "frontend/original notes.txt";
            const string newRelative = "frontend/renamed notes.txt";
            const string goneRelative = "frontend/removed.txt";
            File.WriteAllText(Path.Combine(root, oldRelative), "This content stays identical through the rename.\n");
            File.WriteAllText(Path.Combine(root, goneRelative), "This other content will be removed.\n");
            File.WriteAllText(tracked, "FROM scratch\n");
            Git("add", "--", ".");
            Git("commit", "-m", "fixture");
            Git("mv", "--", oldRelative, newRelative);
            File.Delete(Path.Combine(root, goneRelative));
            File.AppendAllText(tracked, "LABEL example=fixture\n");
            File.WriteAllText(untracked, "new notes\n");
            foreach (var relative in otherPaths)
                File.AppendAllText(Path.Combine(root, relative), "edited\n");

            var engine = new InMemoryOrchestrationEngine();
            workspace = new MainWindowViewModel(engine);
            var failure = AddLocalProjectFixture(workspace, nested);
            Require(failure is null && workspace.DraftProject is not null, "the nested project is admitted");
            var project = workspace.DraftProject!;
            workspace.ActiveThread = engine.CreateThread(project.Id, project.Name, "Diff preview smoke", Selection);
            var inspector = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 640, Height = 690, Content = inspector };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => workspace.InspectorDiffFiles.Any(row => row.RelativePath == "frontend/Dockerfile") &&
                workspace.InspectorDiffFiles.Any(row => row is { RelativePath: "notes.txt", OffersFilePreview: true }) &&
                workspace.InspectorDiffFiles.Any(row => row is { RelativePath: "notes.txt", OffersFilePreview: false }),
                "The Git diff keeps same-spelled paths from the repository and nested project separate.");

            foreach (var relative in otherPaths)
            {
                var outside = workspace.InspectorDiffFiles.SingleOrDefault(row => row.RelativePath == relative && !row.OffersFilePreview);
                Require(outside is not null, "the repository sibling stays visible in the diff overview");
                var row = inspector.GetVisualDescendants().OfType<StackPanel>()
                    .Single(visual => visual.Name == "DiffChangeFileRow" && visual.DataContext == outside);
                Require(!row.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.Name == "OpenDiffFilePreviewButton" && button.IsVisible && button.IsEnabled),
                    "a repository file outside the active nested project does not offer a preview action");
            }
            Require(workspace.IsDiffTab && workspace.ActiveInspectorFile is null,
                "unavailable previews leave the Files panel closed");

            var outsideNotes = workspace.InspectorDiffFiles.Single(row => row.RelativePath == "notes.txt" && !row.OffersFilePreview);
            var insideNotes = workspace.InspectorDiffFiles.Single(row => row.RelativePath == "notes.txt" && row.OffersFilePreview);
            if (outsideNotes.IsExpanded) workspace.ToggleDiffFileExpandedCommand.Execute(outsideNotes);
            if (!insideNotes.IsExpanded) workspace.ToggleDiffFileExpandedCommand.Execute(insideNotes);
            File.WriteAllText(Path.Combine(root, "notes.txt"), "unchanged\n");
            workspace.RefreshDiffFilesCommand.Execute(null);
            Wait(() => !workspace.IsDiffLoading &&
                !workspace.InspectorDiffFiles.Any(row => row.RelativePath == "notes.txt" && !row.OffersFilePreview) &&
                workspace.InspectorDiffFiles.Any(row => row.RelativePath == "notes.txt" && row.OffersFilePreview),
                "the changed repository-only row disappeared from the real Git refresh");
            var remaining = workspace.InspectorDiffFiles.Single(row => row.RelativePath == "notes.txt" && row.OffersFilePreview);
            Require(ReferenceEquals(insideNotes, remaining) && remaining.IsExpanded,
                "Removing a same-spelled outer diff row keeps the nested file's expansion and identity.");

            const BindingFlags instancePrivate = BindingFlags.Instance | BindingFlags.NonPublic;
            var workspaceRequest = typeof(MainWindowViewModel).GetField("_workspaceRequest", instancePrivate)!;
            var rowsRequest = typeof(MainWindowViewModel).GetField("_diffRowsRequest", instancePrivate)!;
            Preview("frontend/Dockerfile", tracked, fromTitle: true);
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Preview("notes.txt", untracked);

            workspace.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => workspace.InspectorDiffFiles.Any(row => row.RelativePath == newRelative),
                "the real staged rename appears in the native Diff");
            var moved = workspace.InspectorDiffFiles.Single(row => row.RelativePath == newRelative);
            var deleted = workspace.InspectorDiffFiles.Single(row => row.RelativePath == goneRelative);
            var renamedTitle = oldRelative + " → " + newRelative;
            Require(inspector.GetVisualDescendants().OfType<Button>().Any(button => ReferenceEquals(button.DataContext, moved) &&
                button.Content is TextBlock label && label.Text == renamedTitle),
                "The native Changes row shows both the original and destination paths of a real Git rename.");
            Require(moved.Status == "R" && moved.ClipboardPath == "renamed notes.txt" && !File.Exists(Path.Combine(root, oldRelative)),
                "copy targets the destination and does not resurrect the previous path");
            Require(deleted.Status == "D" && !deleted.OffersFilePreview &&
                inspector.GetVisualDescendants().OfType<Button>().Any(button => ReferenceEquals(button.DataContext, deleted) &&
                    button.Content is TextBlock label && label.Text == goneRelative),
                "a deleted row only displays its deleted path and offers no preview");
            Preview(newRelative, Path.Combine(root, newRelative), fromTitle: true, displayTitle: renamedTitle);

            workspace.SelectInspectorTabCommand.Execute("Diff");
            var expectedRequest = (int)workspaceRequest.GetValue(workspace)!;
            Wait(() => (int)rowsRequest.GetValue(workspace)! == expectedRequest &&
                !workspace.IsDiffLoading && workspace.InspectorDiffFiles.Count > 0,
                "the exact refreshed native diff is ready for an absolute-path snapshot");
            var source = Path.Combine(Directory.CreateDirectory(Path.Combine(nested, "src")).FullName, "index.ts");
            File.WriteAllText(source, "export const fixture = 1;");
            var entry = new GitFileDiffEntry("A", source, 1, 0, [new("1", "+", "export const fixture = 1;")]);
            var apply = typeof(MainWindowViewModel).GetMethod("ApplyInspectorDiffRows", BindingFlags.Instance | BindingFlags.NonPublic)!;
            apply.Invoke(workspace, [nested, "HEAD", new[] { entry }, root, null]);
            PressDiffAction(source, candidate => candidate.Name == "CopyDiffWorkspacePathButton" ||
                candidate.Tag is string path && path == source, "the absolute in-workspace diff has a mounted copy action");
            var clipboard = window!.Clipboard ?? throw new InvalidOperationException("Headless clipboard is unavailable.");
            var actual = clipboard.TryGetTextAsync();
            Wait(() => actual.IsCompleted, "the native clipboard returns the copied path");
            Require(actual.GetAwaiter().GetResult() == "src/index.ts",
                "The absolute in-workspace diff copies a path relative to the active project.");
            Preview(source, source);

            void Preview(string relative, string expected, bool fromTitle = false, string? displayTitle = null)
            {
                PressDiffAction(relative, fromTitle
                    ? candidate => candidate.Content is TextBlock label && label.Text == (displayTitle ?? relative)
                    : candidate => candidate.Name == "OpenDiffFilePreviewButton",
                    $"diff row '{relative}' exposes a mounted in-app file preview action");
                Wait(() => workspace.IsFilesTab && workspace.ActiveInspectorFile?.FullPath == expected,
                    fromTitle ? "The changed file title opens the exact in-project file in the native preview."
                        : "diff preview opens the exact file in the native Files tab");
            }

            void PressDiffAction(string relative, Func<Button, bool> isAction, string failure)
            {
                // The tracked-only intermediate may detach an untracked row's button even when its model is reused.
                var currentRequest = (int)workspaceRequest.GetValue(workspace)!;
                var timeout = Stopwatch.StartNew();
                while (timeout.Elapsed < TimeSpan.FromSeconds(8))
                {
                    if ((int)workspaceRequest.GetValue(workspace)! == currentRequest &&
                        (int)rowsRequest.GetValue(workspace)! == currentRequest && workspace.IsDiffTab && !workspace.IsDiffLoading &&
                        workspace.InspectorDiffFiles.SingleOrDefault(row => row.RelativePath == relative && row.OffersFilePreview) is { } row)
                    {
                        var target = inspector.GetVisualDescendants().OfType<Button>().SingleOrDefault(candidate =>
                            ReferenceEquals(candidate.DataContext, row) && candidate.IsEffectivelyVisible &&
                            candidate.IsEffectivelyEnabled && isAction(candidate));
                        if (target is not null)
                        {
                            var center = new Point(target.Bounds.Width / 2, target.Bounds.Height / 2);
                            if (target.TranslatePoint(center, window!) is { } point && window!.InputHitTest(point) is Visual hit &&
                                (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit)))
                            {
                                // Do not pump the UI between checking the mounted hit target and dispatching the click.
                                Click(window!, target, settleMs: 0);
                                return;
                            }
                            target.BringIntoView();
                        }
                    }
                    Pump(20);
                }
                throw new InvalidOperationException(failure);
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
