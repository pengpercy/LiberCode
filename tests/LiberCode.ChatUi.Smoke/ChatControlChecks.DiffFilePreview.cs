using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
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
            File.WriteAllText(tracked, "FROM scratch\n");
            Git("add", "--", ".");
            Git("commit", "-m", "fixture");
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
            Wait(() => !workspace.InspectorDiffFiles.Any(row => row.RelativePath == "notes.txt" && !row.OffersFilePreview),
                "the changed repository-only row disappeared from the real Git refresh");
            var remaining = workspace.InspectorDiffFiles.Single(row => row.RelativePath == "notes.txt" && row.OffersFilePreview);
            Require(ReferenceEquals(insideNotes, remaining) && remaining.IsExpanded,
                "Removing a same-spelled outer diff row keeps the nested file's expansion and identity.");

            Preview("frontend/Dockerfile", tracked, fromTitle: true);
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Preview("notes.txt", untracked);

            void Preview(string relative, string expected, bool fromTitle = false)
            {
                var row = workspace.InspectorDiffFiles.Single(value => value.RelativePath == relative && value.OffersFilePreview);
                Pump(100);
                var button = fromTitle
                    ? inspector.GetVisualDescendants().OfType<Button>().Single(candidate => candidate.DataContext == row &&
                        candidate.Content is TextBlock label && label.Text == relative)
                    : inspector.GetVisualDescendants().OfType<Button>()
                        .SingleOrDefault(value => value.Name == "OpenDiffFilePreviewButton" && value.DataContext == row);
                Require(button is { IsVisible: true, IsEnabled: true }, "diff row exposes an in-app file preview action");
                button!.BringIntoView();
                Pump(60);
                Click(window!, button!, settleMs: 0);
                Wait(() => workspace.IsFilesTab && workspace.ActiveInspectorFile?.FullPath == expected,
                    fromTitle ? "The changed file title opens the exact in-project file in the native preview."
                        : "diff preview opens the exact file in the native Files tab");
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
