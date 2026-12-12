using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeHiddenProjectModel()
    {
        const string instance = "project-codex";
        const ProviderDriverKind driver = ProviderDriverKind.Codex;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var chosen = new ModelSelection(instance, driver, "gpt-6.1-sol", "default");
        var preferred = new ModelSelection(instance, driver, "gpt-5.6-sol", "default");
        var provider = new ProviderInstanceInfo(instance, driver, "Offline", "", true, true,
            [new("first", "First in catalog", driver, ["default"], "default"),
             new("gpt-5.6-terra", "Terra", driver, ["default"], "default"),
             new(preferred.ModelId, "Project model", driver, ["default"], "default"),
             new(chosen.ModelId, "Chosen model", driver, ["default"], "default")]);
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("hidden-project", "Fixture", "Offline", chosen);
        var vm = new MainWindowViewModel(engine, staticPreview: true);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var type = typeof(MainWindowViewModel);
        type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
        type.GetMethod("ApplyConfiguredProviders", hidden)!.Invoke(vm, null);
        var visibility = type.GetMethod("WriteHiddenProviderModels", hidden)!;
        var selection = type.GetMethod("CurrentSelection", hidden)!;
        var project = vm.Projects.Single(item => item.Id == thread.ProjectId);
        project.Configuration = project.Configuration with { DefaultModel = preferred };
        vm.ActiveThread = null;
        vm.ActiveThread = thread;
        visibility.Invoke(vm, [instance, new[] { "gpt-5.6-terra", preferred.ModelId }]);

        var window = new MainWindow { Width = 1250, Height = 800, DataContext = vm };
        window.Show();
        try
        {
            Pump(180);
            var trigger = window.FindControl<Composer>("ChatComposer")!.FindControl<Button>("ModelPickerButton")!;
            var start = window.FindControl<WorkspaceSidebar>("Sidebar")!.FindControl<Button>("NewConversationButton")!;
            OpenDraft();
            var pickedHidden = Shows(preferred, "Project model");
            var draft = selection.Invoke(vm, null) as ModelSelection;
            Require(Shows(chosen, "Chosen model") && draft?.ModelId == chosen.ModelId && draft.InstanceId == instance,
                $"Hidden project default: pickedHidden={pickedHidden}, usable={draft is not null}");

            vm.ActiveThread = thread;
            visibility.Invoke(vm, [instance, new[] { "gpt-5.6-terra" }]);
            visibility.Invoke(vm, ["other-instance", new[] { preferred.ModelId }]);
            Pump(120);
            OpenDraft();
            Require(Shows(preferred, "Project model") && selection.Invoke(vm, null) is ModelSelection active &&
                active.ModelId == preferred.ModelId && active.InstanceId == instance,
                "a visible project default still wins independently of another instance's hidden list");

            bool Shows(ModelSelection target, string title) => vm.SelectedProvider?.InstanceId == target.InstanceId &&
                vm.SelectedModel?.Id == target.ModelId && trigger.GetVisualDescendants().OfType<TextBlock>()
                    .Any(label => label.IsEffectivelyVisible && label.Text == title);

            void OpenDraft()
            {
                Require(vm.ActiveThread?.ThreadId == thread.ThreadId && Shows(chosen, "Chosen model") &&
                    start.IsEffectivelyVisible && start.IsEffectivelyEnabled, "the original chosen model and New are visible");
                Click(window, start, 240);
                var original = engine.ListThreads().Single();
                Require(vm.IsProjectDraftOpen && vm.DraftProject == project && trigger.IsEffectivelyVisible &&
                    project.Configuration.DefaultModel == preferred && original.ThreadId == thread.ThreadId &&
                    original.Selection == chosen && original.Turns.Count == 0,
                    "New opens the local draft without sending, creating a thread or rewriting either preference");
            }
        }
        finally { window.Close(); }
    }
}
