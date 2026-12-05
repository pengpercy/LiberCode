using Avalonia.Controls;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Automation;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private const string ScheduledFixtureHostA = "scheduled-alpha.invalid";
    private const string ScheduledFixtureHostB = "scheduled-beta.invalid";

    internal static void ScheduledTargets()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-scheduled-targets-");
        var path = Path.Combine(directory.FullName, "definitions.sqlite");
        var store = ScheduledTaskService.OpenLocal(path, TimeZoneInfo.Utc);
        var local = new ScheduledProjectChoice("fixture-local", "Fixture project");
        var first = new ScheduledProjectChoice("fixture-a", "Same remote project label", Host: ScheduledFixtureHostA);
        var second = new ScheduledProjectChoice("fixture-b", "Same remote project label", Host: ScheduledFixtureHostB);
        var localModel = new ScheduledModelChoice("model-local", "Codex", "fixture-model", "Local model");
        var modelA = new ScheduledModelChoice("same-provider", "Codex", "same-model", "Same remote model label", Host: ScheduledFixtureHostA);
        var modelB = new ScheduledModelChoice("same-provider", "Codex", "same-model", "Same remote model label", Host: ScheduledFixtureHostB);
        ScheduledProjectChoice[] projects = [local, first, second];
        ScheduledModelChoice[] models = [localModel, modelA, modelB];
        var runRequests = 0;
        var navigatorRequests = 0;
        TaskCompletionSource<ScheduledTaskService>? storeGate = null;
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var page = new ScheduledTasksPageViewModel(
            () => storeGate?.Task ?? Task.FromResult(store), () => projects, () => models, _ => [],
            _ => { runRequests++; throw new InvalidOperationException("The offline Settings fixture must never dispatch."); },
            _ => navigatorRequests++, _ => false);
        typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(workspace.Settings, page);
        workspace.Settings.OpenPage("Scheduled Tasks");
        var window = new SettingsWindow { DataContext = workspace.Settings, Width = 950, Height = 760 };
        window.Show();
        try
        {
            Pump(300);
            var view = window.GetVisualDescendants().OfType<ScheduledTasksSettingsView>().Single(candidate => candidate.IsEffectivelyVisible);
            Require(ReferenceEquals(page, view.DataContext), "advanced schedule uses the native settings view");

            var projectPicker = window.FindControl<ComboBox>("ScheduledProjectPicker")!;
            var modelPicker = window.FindControl<ComboBox>("ScheduledModelPicker")!;
            var filter = view.FindControl<ComboBox>("ScheduledEnvironmentFilter")!;
            var mode = window.FindControl<ComboBox>("ScheduledWorkspaceMode")!;
            var branch = window.FindControl<TextBox>("ScheduledWorkspaceBaseBranch")!;
            var checkout = window.FindControl<TextBox>("ScheduledWorkspaceCheckout")!;
            var name = window.FindControl<TextBox>("ScheduledTaskName")!;
            var prompt = window.FindControl<TextBox>("ScheduledTaskPrompt")!;
            var save = window.FindControl<Button>("SaveScheduledTask")!;

            // A local project retains the previous root/project behavior and
            // does not acquire a named host, special checkout or run request.
            view.FindControl<Button>("NewScheduledTask")!.Command!.Execute(null);
            Pump(90);
            Select(projectPicker, item => item is ScheduledProjectChoice project && project.Id == local.Id);
            Select(modelPicker, item => item is ScheduledModelChoice model && model.ProviderId == localModel.ProviderId);
            name.Text = "Local baseline";
            prompt.Text = "Local synthetic prompt";
            Execute(save.Command);
            var localSaved = store.List().Single();
            Require(localSaved.ProjectId == local.Id && string.IsNullOrEmpty(localSaved.EnvironmentHost) &&
                localSaved.WorkspaceMode is null or "project" && localSaved.WorkspaceBaseBranch is null &&
                localSaved.WorkspaceCheckout is null && !localSaved.Enabled &&
                localSaved.ProviderId == localModel.ProviderId, "local default remains paused and uses its project checkout");

            Select(filter, item => item is ScheduledScopeChoice { Host: ScheduledFixtureHostA });
            view.FindControl<Button>("NewScheduledTask")!.Command!.Execute(null);
            Pump(90);
            Select(projectPicker, item => item is ScheduledProjectChoice project &&
                project.Id == first.Id && project.Host == ScheduledFixtureHostA);
            Require(modelPicker.Items.OfType<ScheduledModelChoice>().Any(choice => choice.Host == ScheduledFixtureHostA) &&
                modelPicker.Items.OfType<ScheduledModelChoice>().All(choice => choice.Host == ScheduledFixtureHostA),
                "model choices on the real editor do not cross equal host labels or equal provider/model IDs");
            Select(modelPicker, item => item is ScheduledModelChoice model &&
                model.ProviderId == modelA.ProviderId && model.Host == ScheduledFixtureHostA);
            Select(mode, item => item is ScheduledWorkspaceChoice { Mode: "checkout" });
            checkout.Text = "/srv/synthetic-fixture/checkouts/work";
            name.Text = "Offline advanced target";
            prompt.Text = "Remote provisioning is not part of this synthetic request";
            Execute(save.Command);

            var advanced = store.List().Single(task => task.Title == "Offline advanced target");
            Require(!advanced.Enabled && advanced.ProjectId == first.Id && advanced.EnvironmentHost == ScheduledFixtureHostA &&
                advanced.ProviderId == modelA.ProviderId && advanced.ProviderDriver == modelA.Driver &&
                advanced.ModelId == modelA.ModelId && advanced.WorkspaceMode == "checkout" &&
                advanced.WorkspaceCheckout == "/srv/synthetic-fixture/checkouts/work" &&
                advanced.WorkspaceBaseBranch is null && advanced.DestinationThreadId is null,
                "off-device choice persists exact host, project, model and existing-checkout intent without contacting it");

            // Reopen from the actual saved row. Change checkout intent to a
            // new worktree and ensure unrelated checkout data is not carried.
            Execute(page.EditCommand, page.Rows.Single(row => row.Overview.Task.TaskId == advanced.TaskId));
            Require(page.SelectedProject?.Host == ScheduledFixtureHostA && page.SelectedModel?.Host == ScheduledFixtureHostA &&
                mode.SelectedItem is ScheduledWorkspaceChoice { Mode: "checkout" } && checkout.Text == advanced.WorkspaceCheckout,
                "reopening the stored task restores exact scope rather than the same-named second host");
            Select(mode, item => item is ScheduledWorkspaceChoice { Mode: "worktree" });
            branch.Text = "release/synthetic-worktree";
            Execute(save.Command);
            var worktree = store.List().Single(task => task.TaskId == advanced.TaskId);
            Require(worktree.EnvironmentHost == ScheduledFixtureHostA && worktree.WorkspaceMode == "worktree" &&
                worktree.WorkspaceBaseBranch == "release/synthetic-worktree" && worktree.WorkspaceCheckout is null,
                "worktree mode saves the explicit base and drops the old checkout field");

            Execute(page.EditCommand, page.Rows.Single(row => row.Overview.Task.TaskId == advanced.TaskId));
            name.Text = "Must not silently retarget";
            var gate = new TaskCompletionSource<ScheduledTaskService>(TaskCreationOptions.RunContinuationsAsynchronously);
            storeGate = gate;
            var gatedSave = (IAsyncRelayCommand)save.Command!;
            gatedSave.Execute(null);
            Require(gatedSave.ExecutionTask is { IsCompleted: false },
                "native Save pauses for the controlled local store handoff");
            models = [localModel, modelB];
            storeGate = null;
            gate.SetResult(store);
            AwaitScheduledEditorCommand(gatedSave);
            Require(page.EditorOpen && page.HasFeedback && store.List().Single(task => task.TaskId == advanced.TaskId) == worktree,
                "model disappearance rejects stale save instead of falling back to identical model ID on another host");

            models = [localModel, modelA, modelB];
            projects = [local, first with { Host = ScheduledFixtureHostB }, second];
            Execute(save.Command);
            Require(page.EditorOpen && page.HasFeedback && store.List().Single(task => task.TaskId == advanced.TaskId) == worktree,
                "project moved to another host while open cannot silently retarget or overwrite the durable original");

            // Independent connection reads the same paused definitions and
            // no worker/provider/navigation delegate has received a request.
            var reopened = ScheduledTaskService.OpenLocal(path, TimeZoneInfo.Utc).List();
            Require(reopened.Count == 2 && reopened.Single(task => task.TaskId == worktree.TaskId) == worktree &&
                runRequests == 0 && navigatorRequests == 0,
                "separate SQLite open preserves both routes with no explicit or background execution");
        }
        finally
        {
            window.Close();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }

        Console.WriteLine("Scheduled targets: native exact host/model and checkout/worktree, durable scope, stale route denied, no dispatch.");
    }

    private static void Select(ComboBox combo, Func<object, bool> match)
    {
        var value = combo.Items.Cast<object>().Single(match);
        combo.SelectedItem = value;
        Pump(90);
        Require(Equals(combo.SelectedItem, value), "scheduled picker binds the exact selected item");
    }

    private static void Execute(System.Windows.Input.ICommand? candidate, object? argument = null)
    {
        var command = candidate as IAsyncRelayCommand ?? throw new InvalidOperationException("Missing scheduled command.");
        command.Execute(argument);
        AwaitScheduledEditorCommand(command);
    }

    private static void AwaitScheduledEditorCommand(IAsyncRelayCommand command)
    {
        for (var i = 0; command.ExecutionTask is { IsCompleted: false } && i < 35; i++) Pump(45);
        Require(command.ExecutionTask?.IsCompleted == true, "scheduled editor command completed");
        command.ExecutionTask!.GetAwaiter().GetResult();
        Pump(60);
    }
}
