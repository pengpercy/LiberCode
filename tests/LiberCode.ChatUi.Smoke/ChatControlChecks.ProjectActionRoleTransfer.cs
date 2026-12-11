using System.Reflection;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ProjectActionRoleTransfer()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-action-roles-");
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
        try
        {
            var failure = AddLocalProjectFixture(workspace, fixture.FullName);
            Require(failure is null && workspace.DraftProject is not null, "the disposable settings project is admitted");
            var project = workspace.DraftProject!;
            var settings = workspace.Settings;
            settings.SelectedProject = project;

            Save("Holder", setup: true, settle: true, approve: true);
            var initial = Action("Holder");
            Require(initial.RunOnWorktreeCreate && initial.RunOnSettle, "the initial action owns both roles");
            if (ProjectLifecycleProcess.IsSupported)
                Require(ProjectLifecycleConsent.IsApproved(project.Configuration, initial, project.Id, project.Location),
                    "the original action was explicitly approved for its exact configuration");

            Save("Runner", setup: false, settle: true, approve: false);
            var holder = Action("Holder");
            var runner = Action("Runner");
            Require(holder.RunOnWorktreeCreate && !holder.RunOnSettle && !runner.RunOnWorktreeCreate && runner.RunOnSettle,
                "saving a new settle role releases only settle from the previous project action");
            Require(project.Configuration.ActionApprovals?.ContainsKey(initial.Id) != true &&
                project.Configuration.ActionApprovals?.ContainsKey(runner.Id) != true,
                "approvals are neither retained for changed automatic flags nor inherited by the recipient");

            Save("Manual", setup: false, settle: false, approve: false);
            Require(holder == Action("Holder") && runner == Action("Runner"), "a manual action does not move either automatic role");

            Save("Runner", setup: true, settle: true, approve: false, existing: runner);
            Require(!Action("Holder").RunOnWorktreeCreate && !Action("Holder").RunOnSettle &&
                Action("Runner") is { RunOnWorktreeCreate: true, RunOnSettle: true },
                "editing a recipient takes the setup role without reintroducing duplicate settle");
            Require(Action("Runner").Id == runner.Id, "editing roles preserves the existing action identity");
            Require(project.Configuration.ActionApprovals?.ContainsKey(runner.Id) != true,
                "moving both roles never grants approval to run automatically");

            var legacy = Action("Manual") with { Shortcut = "Alt+Ctrl+Y" };
            var legacyConfig = project.Configuration with
            {
                Actions = project.Configuration.Actions.Select(action => action.Id == legacy.Id ? legacy : action).ToArray()
            };
            typeof(MainWindowViewModel).GetMethod("SaveProjectConfiguration", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(workspace, [project, legacyConfig]);
            var beforeViewing = project.Configuration.Serialize();
            settings.EditProjectActionCommand.Execute(Action("Manual"));
            Require(settings.ActionShortcut == "Ctrl+Alt+Y", "a native project action displays the canonical order of a saved shortcut");
            settings.CancelProjectActionCommand.Execute(null);
            Require(project.Configuration.Serialize() == beforeViewing && Action("Manual").Shortcut == "Alt+Ctrl+Y",
                "viewing and cancelling an existing shortcut does not rewrite settings");
            settings.EditProjectActionCommand.Execute(legacy with { Shortcut = "Ctrl+NotARealKey" });
            Require(settings.ActionShortcut == "Ctrl+NotARealKey", "invalid legacy shortcut text remains visible for correction");
            settings.CancelProjectActionCommand.Execute(null);

            ProjectAction Action(string name) => project.Configuration.Actions.Single(action => action.Name == name);

            void Save(string name, bool setup, bool settle, bool approve, ProjectAction? existing = null)
            {
                settings.EditProjectActionCommand.Execute(existing);
                settings.ActionName = name;
                settings.ActionCommand = "echo fixture " + name; // metadata only; never executed
                settings.ActionOnWorktreeCreate = setup;
                settings.ActionOnSettle = settle;
                settings.ActionApproveAutomatic = approve && ProjectLifecycleProcess.IsSupported;
                settings.SaveProjectActionCommand.Execute(null);
                Require(!settings.IsProjectActionEditorOpen, "the native settings command saves the action");
            }
        }
        finally
        {
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }
    }
}
