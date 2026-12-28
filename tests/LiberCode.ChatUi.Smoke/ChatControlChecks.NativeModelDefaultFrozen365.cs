using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen modelSelection.test.ts:365. The native project's settings
    // default is the counterpart of projectModelSelection; CurrentSelection
    // is the real dispatch selector, not a duplicated test implementation.
    internal static void NativeModelDefaultFrozen365()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string instance = "claudeAgent", modelId = "claude-opus-5-5", projectId = "fixture-project";
        const ProviderDriverKind driver = ProviderDriverKind.Claude;
        var saved = new ModelSelection(instance, driver, modelId, "high");
        var prior = saved with { Effort = "medium" };
        var fixture = Directory.CreateTempSubdirectory("lc-model-default-frozen-365-");
        try
        {
            var db = Path.Combine(fixture.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var seed = store.CreateThread(projectId, "Fixture", "Prior model choice", prior);
            var location = fixture.CreateSubdirectory("checkout").FullName;
            var key = ProjectConfiguration.SettingKey(projectId);
            var configuration = new ProjectConfiguration { DefaultModel = saved, Workspace = "local" }.Serialize();
            store.WriteSetting("project.location:" + projectId, location);
            store.WriteSetting(key, configuration);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);

            var type = typeof(MainWindowViewModel);
            var vm = new MainWindowViewModel(store) { ActiveThread = seed };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var descriptor = new ModelDescriptor(modelId, "Claude Opus 5.5", driver, ["medium", "high"], "medium");
            var provider = new ProviderInstanceInfo(instance, driver, "Offline Claude", "", true, true, [descriptor]);
            type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            type.GetMethod("ApplyConfiguredProviders", hidden)!.Invoke(vm, null);
            var selection = type.GetMethod("CurrentSelection", hidden)!;
            ModelSelection? DispatchSelection() => selection.Invoke(vm, null) as ModelSelection;
            var project = vm.Projects.Single(item => item.Id == projectId);
            var window = new MainWindow { Width = 1440, Height = 900, DataContext = vm };
            try
            {
                window.Show(); window.Activate();
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var trigger = composer.FindControl<Button>("ModelPickerButton")!;
                var start = sidebar.FindControl<Button>("NewConversationButton")!;
                WaitFor(() => vm.ActiveThread?.ThreadId == seed.ThreadId && start.IsEffectivelyVisible &&
                    start.IsEffectivelyEnabled && trigger.IsEffectivelyVisible && DispatchSelection() == prior,
                    "actual prior conversation uses the same catalog model's medium effort");
                Require(project.Configuration.DefaultModel == saved && descriptor.DefaultEffort == "medium",
                    "the registered project settings independently own the non-default high effort");

                Click(window, start, 300);
                WaitFor(() => vm.ActiveThread is null && vm.IsProjectDraftOpen && ReferenceEquals(vm.DraftProject, project) &&
                    !vm.IsOverlayOpen && input.IsEffectivelyVisible && trigger.IsEffectivelyVisible,
                    "physical New conversation opens the actual centered project composer before a thread exists");
                Require(ReferenceEquals(vm.SelectedProvider, provider) && vm.SelectedModel?.Id == modelId &&
                    vm.SelectedEffort == "high" && DispatchSelection() == saved &&
                    trigger.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible &&
                        label.Text == vm.ActiveModelTriggerLabel),
                    "the native pre-thread composer retains the exact saved project dispatch selection, including high effort");
                var persisted = reader.ListThreads().Single();
                Require(persisted.ThreadId == seed.ThreadId && persisted.Selection == prior && persisted.Turns.Count == 0 &&
                    reader.ReadSetting(key) == configuration && reader.ReadSetting("project.location:" + projectId) == location &&
                    reader.ReadProjectComposerDraft(projectId) is null && input.Text is null or "",
                    "no thread or draft was sent or created, and all original persisted model preferences remain exact");
                Console.WriteLine("Native model default frozen :365 accepted: physical pre-thread project composer retains exact saved high effort in production dispatch selection; catalog default medium and prior thread unchanged.");

                // Frozen modelSelection.test.ts:358. Return through the actual
                // sidebar to the saved ordinary conversation, rather than
                // assigning ActiveThread or reconstructing its picker options.
                Button? priorRow = null;
                WaitFor(() => (priorRow = sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == seed.ThreadId)) is not null,
                    "the original saved conversation is a live sidebar row");
                var target = priorRow!;
                target.BringIntoView();
                WaitFor(() => window.InputHitTest(Center(target, window)) is Avalonia.Visual hit &&
                    (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit)),
                    "the exact saved conversation owns the physical sidebar pointer");
                Click(window, target, 300);
                WaitFor(() => vm.ActiveThread?.ThreadId == seed.ThreadId && !vm.IsProjectDraftOpen &&
                    vm.SelectedProvider?.InstanceId == instance && vm.SelectedModel?.Id == modelId &&
                    vm.SelectedEffort == "medium" && DispatchSelection() == prior &&
                    trigger.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible &&
                        label.Text == vm.ActiveModelTriggerLabel),
                    "physical return to existing conversation retains the previously saved medium dispatch option, not the project's high");
                var returned = reader.ListThreads().Single();
                Require(returned.ThreadId == seed.ThreadId && returned.Selection == prior && returned.Turns.Count == 0 &&
                    project.Configuration.DefaultModel == saved && reader.ReadSetting(key) == configuration &&
                    reader.ReadSetting("project.location:" + projectId) == location &&
                    reader.ReadComposerDraft(seed.ThreadId) is null or "" &&
                    reader.ReadProjectComposerDraft(projectId) is null && reader.ReadComposerQueue().Count == 0 &&
                    input.Text is null or "",
                    "actual returned thread, preferences, source path and all unsent state independently remain unchanged");
                Console.WriteLine("Native model selection frozen :358 accepted: physical sidebar reopens the existing saved medium selection after the same project's high pre-thread draft; production dispatch options and durable preferences remain exact.");
            }
            finally
            {
                window.Close();
                type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
