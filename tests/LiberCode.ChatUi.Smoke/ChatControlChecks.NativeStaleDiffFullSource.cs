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
    internal static void NativeStaleDiffFullSource()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-stale-diff-contents-");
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
            var before = string.Concat(Enumerable.Range(1, 40).Select(i => $"line {i}\n"));
            var reviewed = before.Replace("line 30\n", "line 30 changed\n", StringComparison.Ordinal);
            var names = new[] { "coordinate.txt", "tail.txt", "valid.txt" };
            foreach (var relative in names) File.WriteAllText(Path.Combine(fixture.FullName, relative), before);
            Git("add", "--", ".");
            Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"));
            foreach (var relative in names) File.WriteAllText(Path.Combine(fixture.FullName, relative), reviewed);

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, fixture.FullName) is null, "the temporary local Git checkout is selected");
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 720, Height = 720, Content = panel };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => vm.IsDiffTab && !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == names.Length &&
                vm.InspectorDiffFiles.All(file => file.Lines.Any(line => line.Source == "line 30 changed")),
                "the genuine Changes snapshot contains all three exact reviewed Git edits");
            var valid = Row("valid.txt");
            Activate(valid);
            Wait(() => valid.FullVersions is not null && VisibleVersion(valid, "DiffOldVersionText") == before &&
                VisibleVersion(valid, "DiffNewVersionText") == reviewed,
                "unchanged reviewed sources still open both real complete versions in the native inspector");
            vm.ToggleDiffFileExpandedCommand.Execute(valid);

            var coordinate = reviewed.Replace("line 31\n", "edited since\n", StringComparison.Ordinal);
            var tail = reviewed + "line 41 appended\n";
            File.WriteAllText(Path.Combine(fixture.FullName, "coordinate.txt"), coordinate);
            File.WriteAllText(Path.Combine(fixture.FullName, "tail.txt"), tail);
            foreach (var relative in names.Take(2))
            {
                var row = Row(relative);
                Require(row.Lines.All(line => line.Source is not ("edited since" or "line 41 appended")),
                    "the visible diff still represents the old reviewed snapshot before expansion");
                Activate(row);
                Wait(() => !row.IsReadingFullVersions, "the native full-source validation has completed");
                Require(row.FullVersions is null && panel.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.Name == "DiffFullSourceStaleNotice" && ReferenceEquals(text.DataContext, row) && text.IsEffectivelyVisible &&
                    (text.Text is "文件在差异加载后已变更。请刷新改动。" or "The file changed since the diff was loaded. Refresh Changes.")),
                    "the native full-source viewer refuses stale contents and visibly requests a refresh");
                vm.ToggleDiffFileExpandedCommand.Execute(row);
            }

            vm.RefreshDiffFilesCommand.Execute(null);
            Wait(() => !vm.IsDiffLoading && Row("tail.txt").Lines.Any(line => line.Source == "line 41 appended"),
                "the actual refreshed diff incorporates the newly appended text");
            var refreshed = Row("tail.txt");
            Activate(refreshed);
            Wait(() => VisibleVersion(refreshed, "DiffNewVersionText") == tail,
                "refresh permits the new exact full contents once the patch catches up");
            Require(Git("rev-parse", "HEAD") == head &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                File.ReadAllText(Path.Combine(fixture.FullName, "coordinate.txt")) == coordinate &&
                File.ReadAllText(Path.Combine(fixture.FullName, "tail.txt")) == tail &&
                !File.Exists(Path.Combine(fixture.FullName, ".git", "FETCH_HEAD")),
                "stale rejection and refresh neither write the working files/index nor switch or fetch");
            Console.WriteLine("Native stale diff full source regression accepted: valid source, stale hunk and appended tail refused, refreshed exact source and Git unchanged.");

            DiffFileGroupViewModel Row(string name) => vm.InspectorDiffFiles.Single(row => row.RelativePath == name);

            void Activate(DiffFileGroupViewModel row)
            {
                if (!row.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(row);
                Button? button = null;
                Wait(() => (button = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(candidate =>
                    candidate.Name == "OpenDiffVersionsButton" && ReferenceEquals(candidate.DataContext, row) &&
                    candidate.IsEffectivelyVisible && candidate.IsEffectivelyEnabled)) is not null,
                    "the expanded current Changes row mounts the actual full-source button");
                button!.BringIntoView();
                Pump(100);
                Click(window!, button!);
            }

            string? VisibleVersion(DiffFileGroupViewModel row, string control) => panel.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(text => text.Name == control && ReferenceEquals(text.DataContext, row) && text.IsEffectivelyVisible)?.Text;
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = fixture.FullName, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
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
