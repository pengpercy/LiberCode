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
    internal static void NativeRenameDiffFullSource()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-rename-versions-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, ".git", "no-hooks"));
            var project = fixture.CreateSubdirectory("project");
            project.CreateSubdirectory("src");
            File.WriteAllText(Path.Combine(fixture.FullName, ".git", "info", "exclude"), "/project/src/old.ts\n");
            var before = string.Concat(Enumerable.Range(1, 32).Select(i => $"export const original{i:00} = {i};\n"));
            var after = before.Replace("original16 = 16", "original16 = 99", StringComparison.Ordinal);
            const string pure = "export const pureRename = 'same text';\n";
            const string outside = "export const outsideObject = 'not authorized';\n";
            File.WriteAllText(RepoFile("project/src/old.ts"), before);
            File.WriteAllText(RepoFile("project/src/pure-old.ts"), pure);
            File.WriteAllText(RepoFile("outside.ts"), outside);
            Git("add", "-f", "--", "project/src/old.ts", "project/src/pure-old.ts", "outside.ts");
            Git("commit", "-qm", "base");
            Git("mv", "--", "project/src/old.ts", "project/src/new.ts");
            Git("mv", "--", "project/src/pure-old.ts", "project/src/pure-new.ts");
            Git("mv", "--", "outside.ts", "project/src/unauthorized.ts");
            File.WriteAllText(RepoFile("project/src/new.ts"), after);
            const string shadow = "export const currentFileAtOldName = 'not the base';\n";
            File.WriteAllText(RepoFile("project/src/old.ts"), shadow);
            var head = Git("rev-parse", "HEAD");
            var indexPath = Path.Combine(fixture.FullName, ".git", "index");
            var index = File.ReadAllBytes(indexPath);

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, project.FullName) is null, "the authorized project is nested in the disposable Git checkout");
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 760, Height = 720, Content = panel };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count(row => row.Status == "R") == 3,
                "real Git recognized all three renames in the current Changes snapshot");
            DiffFileGroupViewModel Row(string name) =>
                vm.InspectorDiffFiles.Single(row => row.RelativePath == "project/src/" + name);
            var moved = Row("new.ts");
            var pureMove = Row("pure-new.ts");
            var forbidden = Row("unauthorized.ts");
            Require(moved.PreviousPath == "project/src/old.ts" && moved.AddedLines == 1 && moved.RemovedLines == 1 &&
                pureMove.PreviousPath == "project/src/pure-old.ts" && pureMove.AddedLines == 0 && pureMove.RemovedLines == 0 &&
                forbidden.PreviousPath == "outside.ts", "the native rows retain exact old and new Git paths before an action");

            Open(moved);
            Wait(() => Visible(moved, "DiffOldVersionText") == before && Visible(moved, "DiffNewVersionText") == after,
                "the native before pane reads the pinned old name and the after pane reads the new name, not the old disk shadow");
            vm.ToggleDiffFileExpandedCommand.Execute(moved);
            Open(pureMove);
            Wait(() => Visible(pureMove, "DiffOldVersionText") == pure && Visible(pureMove, "DiffNewVersionText") == pure,
                "a pure rename opens equal texts without inventing line edits");
            vm.ToggleDiffFileExpandedCommand.Execute(pureMove);

            if (!forbidden.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(forbidden);
            Pump(60);
            Require(!forbidden.OffersFullVersions && ButtonFor(forbidden) is null && forbidden.FullVersions is null,
                "an in-project destination does not authorize a baseline source outside it");
            vm.ToggleDiffFileExpandedCommand.Execute(forbidden);

            var stale = after + "// edited after the current diff\n";
            File.WriteAllText(RepoFile("project/src/new.ts"), stale);
            Open(moved);
            Wait(() => moved.IsFullVersionSourceStale && !moved.IsReadingFullVersions &&
                panel.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Name == "DiffFullSourceStaleNotice" &&
                    ReferenceEquals(text.DataContext, moved) && text.IsEffectivelyVisible),
                "the same mounted destination refuses full contents if disk changes without a refreshed patch");
            Require(moved.FullVersions is null && Visible(moved, "DiffNewVersionText") is null,
                "no stale full version leaked into the current rename row");
            vm.RefreshDiffFilesCommand.Execute(null);
            Wait(() => !vm.IsDiffLoading && !ReferenceEquals(moved, Row("new.ts")) &&
                Row("new.ts").Lines.Any(line => line.Source == "// edited after the current diff"),
                "refresh replaces the stale row with the actual changed patch");
            var refreshed = Row("new.ts");
            Open(refreshed);
            Wait(() => Visible(refreshed, "DiffOldVersionText") == before && Visible(refreshed, "DiffNewVersionText") == stale,
                "the refreshed row can read the new exact contents");
            Require(Git("rev-parse", "HEAD") == head && index.SequenceEqual(File.ReadAllBytes(indexPath)) &&
                File.ReadAllText(RepoFile("project/src/old.ts")) == shadow &&
                File.ReadAllText(RepoFile("project/src/new.ts")) == stale &&
                File.ReadAllText(RepoFile("project/src/unauthorized.ts")) == outside &&
                !File.Exists(Path.Combine(fixture.FullName, ".git", "FETCH_HEAD")),
                "full versions never modify Git HEAD, index or working files and never fetch");
            Console.WriteLine("Rename full versions: exact sides, pure rename, nested scope, stale and refresh passed.");

            Button? ButtonFor(DiffFileGroupViewModel row) => panel.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.Name == "OpenDiffVersionsButton" &&
                    ReferenceEquals(button.DataContext, row) && button.IsEffectivelyVisible && button.IsEffectivelyEnabled);

            void Open(DiffFileGroupViewModel row)
            {
                if (!row.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(row);
                Button? button = null;
                Wait(() => (button = ButtonFor(row)) is not null, "an expanded in-project rename must mount the full versions button");
                button!.BringIntoView();
                Pump(75);
                Click(window!, button!);
            }

            string? Visible(DiffFileGroupViewModel row, string name) => panel.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(text => text.Name == name && ReferenceEquals(text.DataContext, row) && text.IsEffectivelyVisible)?.Text;
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        string RepoFile(string name) => Path.Combine(fixture.FullName, name);

        string Git(params string[] args)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = fixture.FullName, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var key in info.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(key);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEnd();
            var error = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "disposable Git fixture: " + error);
            return output.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> ready, string label)
        {
            for (var i = 0; i < 180 && !ready(); i++) Pump(25);
            Require(ready(), label);
        }
    }
}
