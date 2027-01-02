using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen serverSettings.test.ts:168. Native physical metadata-only edit,
    // explicit empty override, and reset through the existing owner route.
    // In-memory local project registrations have lexical non-path locations;
    // we neither create nor inspect those locations, import or run an action.
    internal static void NativeProjectActionMetadata168()
    {
        Require(OperatingSystem.IsLinux(), "native Linux fixture");
        var engine = new InMemoryOrchestrationEngine();
        var vm = new MainWindowViewModel(engine, staticPreview: true);
        var settings = vm.Settings;
        settings.StopProviderBackgroundRefresh();

        var defaultAction = new ProjectAction("check", "Check", "npm test", Icon: "play", RunOnWorktreeCreate: false);
        var firstAction = defaultAction with { Command = "npm run lint" };
        var secondAction = defaultAction with { Command = "npm run build" };
        var global = new ProjectConfiguration { Actions = [defaultAction] };
        var firstBefore = new ProjectConfiguration { Title = "First project", Pinned = true };
        var secondBefore = new ProjectConfiguration { Title = "Second project" };
        var first = new ProjectOption("first-project", "First project", "Local", "synthetic-first-project",
            ProjectIconAppearance.FromProjectName("First"), firstBefore);
        var second = new ProjectOption("second-project", "Second project", "Local", "synthetic-second-project",
            ProjectIconAppearance.FromProjectName("Second"), secondBefore);
        var globalBefore = global.Serialize();
        var firstBaseline = firstBefore.Serialize();
        var secondBaseline = secondBefore.Serialize();
        Require(vm.Projects.Count == 0 && vm.Threads.Count == 0 && engine.ListThreads().Count == 0 &&
            !ProjectMachine.Local.IsAbsolute(first.Location) && !ProjectMachine.Local.IsAbsolute(second.Location) &&
            !first.IsRemote && !second.IsRemote && first.HasCustomIcon && second.HasCustomIcon,
            "empty isolated static in-memory desktop, non-path project metadata and no favicon probing");
        vm.Projects.Add(first);
        vm.Projects.Add(second);
        settings.InitializeGlobalProjectActions(global);
        var configurationEvents = new List<(ProjectOption Project, ProjectConfiguration Configuration)>();
        var globalEvents = 0;
        var requested = 0;
        settings.ProjectConfigurationChanged += (project, configuration) =>
            configurationEvents.Add((project, configuration));
        settings.GlobalProjectActionsChanged += _ => globalEvents++;
        settings.ProjectActionRequested += (_, _) => requested++;
        var view = new ProjectSettingsView { DataContext = settings };
        var window = new Window { Width = 1000, Height = 900, Content = new ScrollViewer { Content = view } };
        try
        {
            window.Show();
            window.Activate();
            Pump(160);
            Require(settings.ProjectOptions.SequenceEqual([first, second]) &&
                settings.SelectedProject is null && settings.ProjectActions.SequenceEqual([defaultAction]) &&
                !settings.CanRunProjectActions, "native global metadata and two registered local project owners");
            CheckUnchanged();

            Select(first, [defaultAction], expectedOverride: false);
            Edit(firstAction);
            Require(configurationEvents.Count == 1 && ReferenceEquals(configurationEvents[0].Project, first) &&
                ReferenceEquals(configurationEvents[0].Configuration, first.Configuration) &&
                first.Configuration.OverridesActions && first.Configuration.Actions.SequenceEqual([firstAction]) &&
                second.Configuration.Serialize() == secondBaseline && settings.ActionsFor(second).SequenceEqual([defaultAction]),
                "first project's actual override affects only first owner");
            CheckOtherFields(first, firstBefore);
            var firstUpdate = first.Configuration;
            var firstUpdateBytes = firstUpdate.Serialize();

            Select(second, [defaultAction], expectedOverride: false);
            Edit(secondAction);
            Require(configurationEvents.Count == 2 && ReferenceEquals(configurationEvents[1].Project, second) &&
                ReferenceEquals(configurationEvents[1].Configuration, second.Configuration) &&
                second.Configuration.OverridesActions && second.Configuration.Actions.SequenceEqual([secondAction]) &&
                ReferenceEquals(first.Configuration, firstUpdate) && first.Configuration.Serialize() == firstUpdateBytes,
                "second project's actual override retains first isolated override");
            CheckOtherFields(second, secondBefore);
            var secondUpdate = second.Configuration;
            var secondUpdateBytes = secondUpdate.Serialize();
            Require(settings.ActionsFor(first).SequenceEqual([firstAction]) &&
                settings.ActionsFor(second).SequenceEqual([secondAction]), "frozen independent override vector");
            Console.WriteLine("Native project action metadata 168 overrides: first npm run lint; second npm run build; global npm test; original action ID retained.");
            CheckUnchanged();

            Select(first, [firstAction], expectedOverride: true);
            Press(ButtonFor(settings.DeleteProjectActionCommand, first.Configuration.Actions.Single()));
            Require(settings.IsProjectActionDeleteReviewOpen && configurationEvents.Count == 2 &&
                ReferenceEquals(first.Configuration, firstUpdate), "actual delete review is metadata-only before confirmation");
            var confirmation = view.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Name == "ConfirmProjectActionDeletionButton");
            Press(confirmation);
            Require(configurationEvents.Count == 3 && ReferenceEquals(configurationEvents[2].Project, first) &&
                ReferenceEquals(configurationEvents[2].Configuration, first.Configuration) &&
                first.Configuration.OverridesActions && first.Configuration.Actions.Length == 0 &&
                settings.HasProjectActionOverride && settings.ProjectActions.Count == 0 &&
                ReferenceEquals(second.Configuration, secondUpdate) && second.Configuration.Serialize() == secondUpdateBytes &&
                settings.ActionsFor(second).SequenceEqual([secondAction]) && !settings.IsProjectActionDeleteReviewOpen,
                "actual explicit empty override stays empty while peer retains its metadata");
            CheckOtherFields(first, firstBefore);
            var emptyUpdate = first.Configuration;
            Console.WriteLine("Native project action metadata 168 clear: first explicit empty; second npm run build; global npm test.");
            CheckUnchanged();

            Select(second, [secondAction], expectedOverride: true);
            Select(first, [], expectedOverride: true);
            Press(ButtonFor(settings.ResetProjectActionsCommand));
            Require(configurationEvents.Count == 4 && ReferenceEquals(configurationEvents[3].Project, first) &&
                ReferenceEquals(configurationEvents[3].Configuration, first.Configuration) &&
                !first.Configuration.OverridesActions && first.Configuration.Actions.Length == 0 &&
                settings.ActionsFor(first).SequenceEqual([defaultAction]) && settings.ProjectActions.SequenceEqual([defaultAction]) &&
                !settings.HasProjectActionOverride && ReferenceEquals(second.Configuration, secondUpdate) &&
                second.Configuration.Serialize() == secondUpdateBytes && settings.ActionsFor(second).SequenceEqual([secondAction]),
                "actual restore global metadata leaves other project overridden");
            CheckOtherFields(first, firstBefore);
            Require(emptyUpdate.OverridesActions && emptyUpdate.Actions.Length == 0 && firstUpdate.Serialize() == firstUpdateBytes,
                "retained prior immutable project snapshots are not modified");
            Select(second, [secondAction], expectedOverride: true);
            Select(first, [defaultAction], expectedOverride: false);
            CheckUnchanged();
            Console.WriteLine("Native project action metadata 168 accepted: physical scoped edit, explicit empty and reset preserve both current and prior owner metadata; no project-file read, shell, run, approval or import.");
        }
        finally
        {
            window.Close();
            vm.CloseOrchestration();
        }

        void Select(ProjectOption project, ProjectAction[] expected, bool expectedOverride)
        {
            // Existing native project-selection property; relative synthetic
            // owner locations are refused by ReadProjectFilesAsync before I/O.
            settings.SelectedProject = project;
            Pump(160);
            Require(ReferenceEquals(settings.SelectedProject, project) &&
                settings.HasProjectActionOverride == expectedOverride &&
                settings.ProjectActions.SequenceEqual(expected) &&
                settings.ProjectActionRows.Select(row => row.Action).SequenceEqual(expected) &&
                settings.ProjectActionRows.All(row => ReferenceEquals(row.Project, project)) &&
                !settings.HasImportableProjectActions && settings.ProjectFileError == "" &&
                settings.ProjectFolders.Count == 0 && settings.ProjectCheckouts.Count == 0,
                "actual selected native owner, action list and no project-file discovery");
            foreach (var action in expected)
            {
                var row = settings.ProjectActionRows.Single(candidate => candidate.Action == action);
                Require(view.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.IsEffectivelyVisible && text.DataContext is ScopedProjectAction shown &&
                    ReferenceEquals(shown.Project, project) && ReferenceEquals(shown.Action, row.Action) &&
                    text.Text == action.Command), "actual mounted scoped row displays expected literal command metadata");
            }
            Require(view.GetVisualDescendants().OfType<Button>().Count(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, settings.ResetProjectActionsCommand)) ==
                (expectedOverride ? 1 : 0), "actual reset button visibility follows exact override state");
        }

        void Edit(ProjectAction replacement)
        {
            var original = settings.ProjectActions.Single();
            Press(ButtonFor(settings.EditProjectActionCommand, original));
            Require(settings.IsProjectActionEditorOpen && settings.ActionName == "Check" &&
                settings.ActionCommand == original.Command && !settings.ActionOnWorktreeCreate &&
                !settings.ActionOnSettle && !settings.ActionApproveAutomatic && !settings.CanApproveProjectLifecycle,
                "actual editor loads exact existing manual action without approval");
            var commandField = view.GetVisualDescendants().OfType<TextBox>().Single(field =>
                field.IsEffectivelyVisible && field.PlaceholderText is "Shell command" or "Shell 命令");
            commandField.BringIntoView();
            Pump(90);
            var point = Center(commandField, window);
            Require(window.InputHitTest(point) is Visual hit &&
                (ReferenceEquals(hit, commandField) || commandField.IsVisualAncestorOf(hit)),
                "physical input target is the actual metadata editor");
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Require(commandField.IsFocused, "actual command field has focus");
            commandField.SelectAll();
            window.KeyTextInput(replacement.Command);
            Pump(80);
            Require(settings.ActionCommand == replacement.Command && !settings.ActionOnWorktreeCreate &&
                !settings.ActionOnSettle && !settings.ActionApproveAutomatic, "typed literal metadata only");
            Press(ButtonFor(settings.SaveProjectActionCommand));
            Require(!settings.IsProjectActionEditorOpen && !settings.HasProjectSettingsFeedback &&
                settings.ProjectActions.SequenceEqual([replacement]), "actual native save preserves frozen action identity");
        }

        Button ButtonFor(ICommand command, ProjectAction? action = null) =>
            view.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, command) &&
                (action is null ? button.CommandParameter is null : ReferenceEquals(button.CommandParameter, action)));

        void Press(Button button)
        {
            Require(button.IsEffectivelyEnabled, "metadata-only control is enabled");
            button.BringIntoView();
            Pump(90);
            var point = Center(button, window);
            Require(window.InputHitTest(point) is Visual hit &&
                (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)), "actual metadata button hit");
            Click(window, button);
        }

        void CheckOtherFields(ProjectOption project, ProjectConfiguration before)
        {
            var actual = project.Configuration;
            Require((actual with { Actions = before.Actions, OverridesActions = before.OverridesActions,
                ActionApprovals = before.ActionApprovals }).Serialize() == before.Serialize() &&
                actual.ActionApprovals is not { Count: > 0 } &&
                actual.Actions.All(action => !action.RunOnWorktreeCreate && !action.RunOnSettle &&
                    !action.StopOnSettle && !action.AutoOpenPreview && action.PreviewUrl is null),
                "all non-action configuration, no approval and no automatic action preserved");
        }

        void CheckUnchanged()
        {
            Require(vm.Projects.SequenceEqual([first, second]) && vm.Threads.Count == 0 &&
                engine.ListThreads().Count == 0 && vm.ActiveThread is null && vm.DraftProject is null && vm.Terminals.Count == 0 &&
                settings.ActionsFor(null).SequenceEqual([defaultAction]) && global.Serialize() == globalBefore &&
                firstBefore.Serialize() == firstBaseline && secondBefore.Serialize() == secondBaseline &&
                globalEvents == 0 && requested == 0 && !settings.ActionApproveAutomatic,
                "registered project identity, global metadata, immutable originals and no execution/threads/terminals");
        }
    }
}
