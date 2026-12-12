using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDefaultBranchChanges()
    {
        var repo = Directory.CreateTempSubdirectory("libercode-default-branch-changes-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            File.WriteAllText(Path.Combine(repo.FullName, "base.txt"), "common\n");
            Git("add", "--", "base.txt");
            Git("commit", "-qm", "Common base");
            var baseline = Git("rev-parse", "HEAD");
            File.WriteAllText(Path.Combine(repo.FullName, "unpushed.txt"), "unpushed\n");
            Git("add", "--", "unpushed.txt");
            Git("commit", "-qm", "Unpushed change");
            var head = Git("rev-parse", "HEAD");

            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(workspace, repo.FullName) is null, "the disposable main checkout is selected");
            var panel = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 720, Height = 620, Content = panel };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Await(() => workspace.DiffCompareRef == "HEAD" && !workspace.IsDiffLoading &&
                workspace.DiffTotalAddedLabel == "+0" &&
                !string.IsNullOrEmpty(workspace.InspectorWorkspaceStatus),
                "the real Changes view without a remote copy compares to HEAD");
            Require(workspace.InspectorDiffFiles.Count == 0, "without a remote copy, a clean default checkout has no Changes rows");

            // Only register a saved remote-tracking ref. Its endpoint cannot
            // be contacted, and no fetch/push/branch switch is used.
            Git("remote", "add", "origin", Path.Combine(repo.FullName, ".inert-remote"));
            Git("update-ref", "refs/remotes/origin/main", baseline);
            var refs = Git("for-each-ref", "--format=%(refname)%09%(objectname)");
            var index = File.ReadAllBytes(Path.Combine(repo.FullName, ".git", "index"));
            workspace.RefreshDiffFilesCommand.Execute(null);
            // Wait for the exact automatic frame; a slow reload and the old empty HEAD
            // view are not equivalent to the native origin/main Changes result.
            for (var tick = 0; tick < 150 && (workspace.IsDiffLoading || workspace.DiffCompareRef != "origin/main"); tick++)
                Pump(25);
            Require(workspace.DiffCompareRef == "origin/main" &&
                workspace.InspectorDiffFiles.SingleOrDefault() is { RelativePath: "unpushed.txt", AddedLines: 1, RemovedLines: 0 },
                "the native default-branch Changes view compares with its cached remote copy and shows the unpushed commit");

            var trigger = panel.FindControl<Button>("DiffCompareTargetButton")!;
            trigger.Flyout!.ShowAt(trigger);
            var picker = (StackPanel)((Flyout)trigger.Flyout).Content!;
            var search = picker.Children.OfType<TextBox>().Single();
            var choices = (ItemsControl)picker.Children.OfType<ScrollViewer>().Single().Content!;
            Await(() => choices.Items.Count >= 3, "the actual Changes picker lists HEAD and both tracked copies");
            search.Text = "HEAD";
            Await(() => choices.Items.Count == 1, "the explicit HEAD choice remains available");
            search.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Await(() => workspace.DiffCompareRef == "HEAD" && !workspace.IsDiffLoading &&
                workspace.InspectorDiffFiles.Count == 0, "explicit HEAD still takes precedence over automatic default-branch comparison");
            Require(Git("rev-parse", "HEAD") == head && Git("symbolic-ref", "HEAD") == "refs/heads/main" &&
                Git("for-each-ref", "--format=%(refname)%09%(objectname)") == refs &&
                File.ReadAllBytes(Path.Combine(repo.FullName, ".git", "index")).SequenceEqual(index) &&
                !File.Exists(Path.Combine(repo.FullName, ".git", "FETCH_HEAD")),
                "automatic and explicit comparison do not change index, refs, checkout or contact a remote");
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            repo.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = repo.FullName, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEnd();
            var error = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "inert temporary Git fixture: " + error);
            return output.TrimEnd('\r', '\n');
        }

        static void Await(Func<bool> ready, string label)
        {
            for (var i = 0; i < 150 && !ready(); i++) Pump(25);
            Require(ready(), label);
        }
    }
}
