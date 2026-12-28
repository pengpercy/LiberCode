using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen mobile modelOptions.test.ts:321. Known machine catalog contains
    // exactly one available model; the selected named no-thread project
    // explicitly disables its provider. The native picker must exclude it.
    internal static void NativeProjectDisabledModelPickerFrozen321()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string instance = "codex_work", modelId = "model-a", disabledId = "project-a", enabledId = "project-b";
        const string disabledLabel = "Disabled fixture", enabledLabel = "Enabled fixture";
        const ProviderDriverKind driver = ProviderDriverKind.Codex;
        var emptySelection = new ModelSelection("", driver, "", "");
        var selection = new ModelSelection(instance, driver, modelId, "");
        var provider = new ProviderInstanceInfo(instance, driver, "Codex Work", "", true, true,
            [new(modelId, "Model A", driver, [], "")]);
        var folder = Directory.CreateTempSubdirectory("lc-project-disabled-picker-321-");
        try
        {
            var database = Path.Combine(folder.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var disabled = store.CreateThread(disabledId, disabledLabel, "Disabled project anchor", emptySelection);
            var enabled = store.CreateThread(enabledId, enabledLabel, "Enabled project anchor", selection);
            var disabledPath = folder.CreateSubdirectory(disabledId).FullName;
            var enabledPath = folder.CreateSubdirectory(enabledId).FullName;
            var disabledKey = ProjectConfiguration.SettingKey(disabledId);
            var enabledKey = ProjectConfiguration.SettingKey(enabledId);
            var disabledSettings = new ProjectConfiguration { Workspace = "local", DisabledProviderInstances = [instance] }.Serialize();
            var enabledSettings = new ProjectConfiguration { Workspace = "local", DefaultModel = selection }.Serialize();
            store.WriteSetting("project.location:" + disabledId, disabledPath);
            store.WriteSetting("project.location:" + enabledId, enabledPath);
            store.WriteSetting(disabledKey, disabledSettings);
            store.WriteSetting(enabledKey, enabledSettings);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var type = typeof(MainWindowViewModel);
            var vm = new MainWindowViewModel(store) { ActiveThread = disabled };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            type.GetMethod("ApplyConfiguredProviders", hidden)!.Invoke(vm, null);
            var current = type.GetMethod("CurrentSelection", hidden)!;
            var window = new MainWindow { Width = 1440, Height = 900, DataContext = vm };
            try
            {
                window.Show(); window.Activate();
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var start = sidebar.FindControl<Button>("NewConversationButton")!;
                var trigger = composer.FindControl<Button>("ModelPickerButton")!;
                var picker = composer.FindControl<ProviderModelPicker>("ModelPicker")!;
                var popup = composer.FindControl<Popup>("ModelPopup")!;
                var search = picker.FindControl<TextBox>("ModelSearchField")!;
                var blocked = vm.Projects.Single(project => project.Id == disabledId);
                var allowed = vm.Projects.Single(project => project.Id == enabledId);
                WaitFor(() => window.IsActive && vm.ActiveThread?.ThreadId == disabled.ThreadId &&
                    start.IsEffectivelyVisible && start.IsEffectivelyEnabled && !vm.IsOverlayOpen,
                    "the ordinary disabled project anchor is mounted without a model selection");
                Require(vm.Providers.SequenceEqual(new[] { provider }) && provider.IsAvailable && provider.IsAuthenticated &&
                    blocked.Configuration.IsProviderDisabled(instance) && !allowed.Configuration.IsProviderDisabled(instance) &&
                    Durable(), "same known machine provider, exact project-only override, independent durable anchors");

                NewDraft(disabledLabel, blocked);
                Require(vm.ActiveThread is null && vm.SelectedProvider is null && vm.SelectedModel is null &&
                    current.Invoke(vm, null) is null && vm.SessionProviders.Count() == 0,
                    "exact frozen no-thread disabled project starts without any current eligible model");
                OpenPicker();
                Require(vm.PickerProviders.All(row => row.Provider is null) && vm.PickerModels.Count == 0 &&
                    !vm.HasPickerModels && !VisibleProviderRows().Any() && !VisibleModelRows().Any() &&
                    vm.Providers.SequenceEqual(new[] { provider }) && Durable(),
                    "actual mounted no-thread project picker excludes the sole enabled machine provider and model");
                window.KeyTextInput(modelId);
                WaitFor(() => search.Text == modelId && vm.ModelSearch == modelId && !vm.HasPickerModels &&
                    vm.PickerModels.Count == 0 && !VisibleModelRows().Any(),
                    "actual exact model search cannot rediscover project-disabled model");
                ClosePicker();
                Console.WriteLine("Native disabled project picker frozen :321 vector: actual no-thread project-a has no provider/model rows even exact search, global known codex_work remains available.");

                NewDraft(enabledLabel, allowed);
                Require(vm.ActiveThread is null && current.Invoke(vm, null) is ModelSelection picked && picked == selection &&
                    vm.SessionProviders.Single().InstanceId == instance,
                    "unchanged same machine inventory remains eligible in separate project without override");
                OpenPicker();
                WaitFor(() => vm.PickerProviders.Any(row => row.Provider?.InstanceId == instance) &&
                    VisibleProviderRows().Any(row => row.Provider?.InstanceId == instance) &&
                    vm.PickerModels.Any(row => row.Provider.InstanceId == instance && row.Model.Id == modelId && row.IsSelectable) &&
                    VisibleModelRows().Any(row => row.Provider.InstanceId == instance && row.Model.Id == modelId && row.IsSelectable),
                    "same machine Codex Work and Model A are real selectable rows in enabled sibling project");
                window.KeyTextInput(modelId);
                WaitFor(() => search.Text == modelId && vm.PickerModels.Count == 1 &&
                    VisibleModelRows().SingleOrDefault() is { IsSelectable: true } row &&
                    row.Provider.InstanceId == instance && row.Model.Id == modelId,
                    "same exact physical query finds model in enabled sibling only");
                ClosePicker();
                Require(Durable() && vm.Providers.SequenceEqual(new[] { provider }) &&
                    blocked.Configuration.IsProviderDisabled(instance) && !allowed.Configuration.IsProviderDisabled(instance),
                    "project switching and real picker queries make no config, provider, conversation or draft writes");
                Console.WriteLine("Native disabled project picker frozen :321 accepted: disabled no-thread project excludes machine model, enabled local peer exposes same exact selectable model; durable overrides unchanged.");

                bool Durable() => reader.ListThreads().Count == 2 &&
                    reader.GetThread(disabled.ThreadId) is { Turns.Count: 0 } a && a.Selection == emptySelection &&
                    reader.GetThread(enabled.ThreadId) is { Turns.Count: 0 } b && b.Selection == selection &&
                    reader.ReadSetting(disabledKey) == disabledSettings && reader.ReadSetting(enabledKey) == enabledSettings &&
                    reader.ReadSetting("project.location:" + disabledId) == disabledPath &&
                    reader.ReadSetting("project.location:" + enabledId) == enabledPath &&
                    reader.ReadSetting("providers.configured") == "[]" && reader.ReadComposerQueue().Count == 0 &&
                    reader.ReadProjectComposerDraft(disabledId) is null && reader.ReadProjectComposerDraft(enabledId) is null &&
                    reader.ReadComposerDraft(disabled.ThreadId) is null or "" &&
                    reader.ReadComposerDraft(enabled.ThreadId) is null or "" && input.Text is null or "";
                IEnumerable<PickerProvider> VisibleProviderRows() => picker.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                        button.DataContext is PickerProvider { Provider: not null })
                    .Select(button => (PickerProvider)button.DataContext!);
                IEnumerable<PickerModel> VisibleModelRows() => picker.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.Classes.Contains("pickerRow") && button.IsEffectivelyVisible &&
                        button.IsEffectivelyEnabled && button.DataContext is PickerModel)
                    .Select(button => (PickerModel)button.DataContext!);
                void NewDraft(string label, ProjectOption project)
                {
                    Click(window, start, 300);
                    ChooseNativeShortcutProject(window, label);
                    WaitFor(() => vm.ActiveThread is null && vm.IsNamedProjectDraft && ReferenceEquals(vm.DraftProject, project) &&
                        input.IsFocused && trigger.IsEffectivelyVisible,
                        "actual project chooser opens exact named no-thread native composer");
                }
                void OpenPicker()
                {
                    Click(window, trigger, 180);
                    WaitFor(() => vm.IsModelPickerOpen && popup.IsOpen && picker.IsEffectivelyVisible && search.IsFocused &&
                        ReferenceEquals(TopLevel.GetTopLevel(picker), window), "actual owned native model picker opens");
                }
                void ClosePicker()
                {
                    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    WaitFor(() => !vm.IsModelPickerOpen && !popup.IsOpen, "physical Escape closes native chooser");
                }
            }
            finally { foreach (var child in window.OwnedWindows.ToArray()) child.Close(); window.Close(); type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null); }
        }
        finally { folder.Delete(recursive: true); }
    }
}
