using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Automation;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeScheduledWorktreeBase()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "scheduled-worktree-base";
        const string taskName = "Paused Worktree fixture";
        const string prompt = "This fixture must never run.";
        var fixture = Directory.CreateTempSubdirectory("libercode-scheduled-worktree-base-");
        try
        {
            var repo = fixture.CreateSubdirectory("repo").FullName;
            Git("init", "-b", "master");
            File.WriteAllText(Path.Combine(repo, "README"), "isolated repository\n");
            Git("add", "README");
            Git("commit", "-m", "seed");
            foreach (var name in new[] { "release", "feature", "feat\u00a0", "\u00a0" }) Git("branch", name);
            var originalWorktrees = Git("worktree", "list", "--porcelain");
            var dbPath = Path.Combine(fixture.FullName, "desktop.db");
            using var database = new SqliteOrchestrationEngine(dbPath);
            var selection = new ModelSelection("scheduler-offline", ProviderDriverKind.Codex, "fixture", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Codex", "", true, true,
                [new(selection.ModelId, "Fixture", selection.Driver, [], "")]);
            var origin = database.CreateThread(projectId, "Scheduled local project", "Original conversation", selection);
            database.WriteSetting("project.location:" + projectId, repo);
            database.WriteSetting("scheduledTasks.timeZone", TimeZoneInfo.Utc.Id);
            var workspace = new MainWindowViewModel(database) { ActiveThread = origin };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, new[] { provider });
            var page = workspace.Settings.ScheduledTasks!;
            workspace.Settings.OpenPage("Scheduled Tasks");
            var window = new SettingsWindow { DataContext = workspace.Settings, Width = 1040, Height = 920 };
            try
            {
                window.Show();
                Pump(280);
                var view = window.GetVisualDescendants().OfType<ScheduledTasksSettingsView>().Single(v => v.IsEffectivelyVisible);
                Click(window, view.FindControl<Button>("NewScheduledTask")!);
                WaitFor(() => page.EditorOpen && page.SelectedProject?.Id == projectId && page.SelectedModel?.ModelId == selection.ModelId,
                    "W1117 real Settings opens the editor for the only registered local project and model.");
                window.FindControl<TextBox>("ScheduledTaskName")!.Text = taskName;
                window.FindControl<TextBox>("ScheduledTaskPrompt")!.Text = prompt;
                window.FindControl<ComboBox>("ScheduledTriggerType")!.SelectedIndex = 2;
                window.FindControl<TextBox>("ScheduledValueInput")!.Text = "5";
                var workspaceMode = window.FindControl<ComboBox>("ScheduledWorkspaceMode")!;
                workspaceMode.SelectedItem = page.WorkspaceModes.Single(x => x.Mode == "worktree");
                var input = window.FindControl<TextBox>("ScheduledWorkspaceBaseBranch")!;
                var save = window.FindControl<Button>("SaveScheduledTask")!;

                Enter(" release ");
                Press(save);
                Require(!page.EditorOpen && Read() is { WorkspaceBaseBranch: "release" },
                    "W1117 preflight saves the explicit trimmed release ref as a paused Worktree task.");
                Console.WriteLine("W1117 native preflight: real Settings saved the paused Worktree task with exact explicit release.");
                Edit();
                Enter("feat\u00a0");
                Press(save);
                if (!page.EditorOpen && Read().WorkspaceBaseBranch == "feat")
                    Console.WriteLine("W1117 native old outcome: the paused task saved feat after losing its final NBSP.");
                Require(!page.EditorOpen && Read().WorkspaceBaseBranch == "feat\u00a0",
                    "W1117 red: a real paused Worktree schedule preserves the exact valid NBSP branch.");
                CheckEdit("\u00a0", "\u00a0");
                CheckEdit("", "master");
                Git("update-ref", "refs/remotes/origin/develop", "HEAD");
                Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/develop");
                CheckEdit(" ", "refs/remotes/origin/develop");
                Require(page.Rows.Single().Metadata.Contains("origin/develop", StringComparison.Ordinal) &&
                    !page.Rows.Single().Metadata.Contains("refs/remotes/", StringComparison.Ordinal),
                    "W1117 a paused task shows the exact short remote label while SQLite retains the unambiguous full ref.");
                Require(Git("worktree", "list", "--porcelain") == originalWorktrees &&
                    database.ListManagedWorktrees(projectId).Count == 0 &&
                    database.ListThreads() is [{ Turns.Count: 0 }] && database.ReadComposerQueue().Count == 0,
                    "W1117 editing paused schedules leaves conversation, queue and worktree inventory unchanged.");
                Console.WriteLine("W1117 native Scheduled Worktree: exact ASCII/NBSP selections and verified blank defaults persisted without a run.");

                ScheduledTaskRecord Read()
                {
                    var entry = ScheduledTaskService.OpenLocal(dbPath + ".schedules.db", TimeZoneInfo.Utc).ListOverview().Single();
                    var task = entry.Task;
                    Require(task.Title == taskName && task.Prompt == prompt && task.ProjectId == projectId &&
                        task.WorkspaceMode == "worktree" && !task.Enabled && !task.AllowBackground &&
                        !task.AllowLinuxBackground && entry.NextAt is null && task.LastRunAt is null,
                        "W1117 reopen of actual Settings SQLite sees the paused exact task, with no run.");
                    return task;
                }
                void Edit()
                {
                    Press(view.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, page.EditCommand) && ReferenceEquals(b.CommandParameter, page.Rows.Single())));
                    Require(page.EditorOpen && page.UsesWorktree && !page.Enabled, "W1117 real edit keeps the paused Worktree task.");
                }
                void CheckEdit(string raw, string expected)
                {
                    Edit();
                    Enter(raw);
                    Press(save);
                    Require(!page.EditorOpen && Read().WorkspaceBaseBranch == expected,
                        "W1117 exact disabled SQLite ref: " + expected);
                }
                void Enter(string value)
                {
                    input.BringIntoView();
                    Pump(45);
                    Require(input.IsEffectivelyVisible && (input.Focus() || input.IsFocused) && !page.Enabled,
                        "W1117 visible ref field accepts input while paused.");
                    input.SelectAll();
                    if (value.Length == 0) input.Text = "";
                    else window.KeyTextInput(value);
                    WaitFor(() => input.Text == value && page.WorkspaceBaseBranch == value,
                        "W1117 the native field and bound model retained exact input bytes before Save.");
                }
                void Press(Button button)
                {
                    var command = (IAsyncRelayCommand)button.Command!;
                    button.BringIntoView();
                    WaitFor(() => button.IsEffectivelyEnabled && button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                        window.InputHitTest(Center(button, window)) is Visual hit &&
                        (button == hit || button.IsVisualAncestorOf(hit)), "W1117 physical pointer hits the intended Settings action.");
                    Click(window, button);
                    WaitFor(() => command.ExecutionTask is { IsCompletedSuccessfully: true },
                        "W1117 the clicked normal Settings command completed.");
                }
            }
            finally { window.Close(); Close(workspace); }

            string Git(params string[] args)
            {
                var start = new ProcessStartInfo("git") { WorkingDirectory = repo };
                foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                    start.Environment.Remove(key);
                start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
                foreach (var arg in new[] { "-c", "user.email=fixture@example.invalid", "-c", "user.name=Fixture",
                             "-c", "commit.gpgSign=false", "-c", "core.hooksPath=.no-fixture-hooks" }.Concat(args))
                    start.ArgumentList.Add(arg);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var result = Task.Run(() => ProjectMachine.RunProcessAsync(start, null, timeout.Token)).GetAwaiter().GetResult();
                Require(result.ExitCode == 0, "W1117 owned synthetic repository command completed: " + result.StdErr);
                return result.StdOut;
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
