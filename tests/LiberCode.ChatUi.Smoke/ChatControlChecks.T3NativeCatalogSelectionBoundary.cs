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
    internal static void T3NativeCatalogSelectionBoundary()
    {
        const string instance = "catalog-main";
        const string otherInstance = "catalog-other";
        const string absent = "fixture-retired-slug";
        const string replacement = "fixture-supported-model";
        var stored = new ModelSelection(instance, ProviderDriverKind.Codex, absent, "high");
        var retired = new ModelDescriptor(absent, "Stored fixture model", stored.Driver, ["default", "high"], "default");
        var available = new ModelDescriptor(replacement, "Available fixture model", stored.Driver, ["default"], "default");
        var unrelated = retired with { Label = "Unrelated same slug" };
        var owner = new ProviderInstanceInfo(instance, stored.Driver, "Native owner", "", true, true, [retired, available]);
        var peer = new ProviderInstanceInfo(otherInstance, stored.Driver, "Native peer", "", true, true, [unrelated]);

        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("catalog-gap", "Fixture", "Offline catalog", stored);
        var workspace = new MainWindowViewModel(engine, staticPreview: true);
        var providers = typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!;
        var apply = typeof(MainWindowViewModel).GetMethod("ApplyConfiguredProviders", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Load(owner, peer);
        workspace.ActiveThread = null;
        workspace.ActiveThread = thread;
        Require(workspace.SelectedModel?.Id == absent && workspace.SelectedProvider?.InstanceId == instance &&
            workspace.SelectedEffort == "high", "the fixture starts with the selected model and exact saved effort");

        var window = new MainWindow { Width = 1150, Height = 740, DataContext = workspace };
        window.Show();
        try
        {
            Pump(140);
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var trigger = composer.FindControl<Button>("ModelPickerButton")!;
            Click(window, trigger);
            Require(workspace.IsModelPickerOpen, "actual native toolbar opens the offline model selector");

            Load(owner with { Models = [available] }, peer);
            Pump(100);
            var picker = composer.FindControl<ProviderModelPicker>("ModelPicker")!;
            var search = picker.FindControl<TextBox>("ModelSearchField")!;
            search.Text = absent;
            Pump(140);
            var (disabled, enabled) = (Row(instance), Row(otherInstance));
            var placeholder = (PickerModel)disabled.DataContext!;
            Require(!disabled.IsEffectivelyEnabled && enabled.IsEffectivelyEnabled &&
                placeholder.IsSelected && placeholder.Model.Label == retired.Label &&
                workspace.ActiveModelTriggerLabel.StartsWith(retired.Label, StringComparison.Ordinal) &&
                workspace.SelectedModel is null && workspace.PickerEfforts.Count == 0 &&
                engine.GetThread(thread.ThreadId)!.Selection == stored,
                "a catalog omission keeps exact stored identity as a disabled row, not the other instance's selectable slug");
            workspace.SelectModelCommand.Execute(placeholder);
            Require(workspace.SelectedModel is null && workspace.SelectedProvider is null,
                "a disabled placeholder cannot become a model choice through the command either");

            Load(owner, peer);
            Pump(120);
            Require(workspace.SelectedProvider?.InstanceId == instance && workspace.SelectedModel?.Id == absent &&
                workspace.SelectedEffort == "high" && Row(instance).IsEffectivelyEnabled,
                "the exact catalog row becoming available restores the saved model and option");
            search.Text = replacement;
            Pump(100);
            var fallback = (PickerModel)Row(instance, replacement).DataContext!;
            workspace.SelectModelCommand.Execute(fallback);
            Require(workspace.SelectedProvider?.InstanceId == instance && workspace.SelectedModel?.Id == replacement &&
                workspace.SelectedEffort == "default" && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "an explicit in-memory selection uses the new model's options without dispatching");

            Button Row(string providerId, string slug = absent) => picker.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && button.Classes.Contains("slideOption") &&
                    button.DataContext is PickerModel item && item.Provider.InstanceId == providerId && item.Model.Id == slug);
        }
        finally { window.Close(); }

        void Load(params ProviderInstanceInfo[] inventory)
        {
            providers.SetValue(workspace, inventory);
            apply.Invoke(workspace, null);
        }
    }
}
