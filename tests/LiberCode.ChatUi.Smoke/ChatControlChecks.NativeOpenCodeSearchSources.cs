using System.Reflection;
using Avalonia;
using Avalonia.Automation;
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
    internal static void NativeOpenCodeSearchSources()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string instance = "opencode_work", label = "Claude Fable 5", projectId = "fixture-project";
        const ProviderDriverKind driver = ProviderDriverKind.OpenCode;
        (string Id, string Label)[] sources = [("anthropic", "Anthropic"), ("github-copilot", "GitHub Copilot"),
            ("opencode", "OpenCode Zen")];
        string Model(string source) => source + "/claude-fable-5";
        var catalog = sources.Select(source => new ModelDescriptor(Model(source.Id), label, driver, [], "", SubProvider: source.Label)).ToArray();
        var provider = new ProviderInstanceInfo(instance, driver, "OpenCode Work", "", true, true, catalog);
        var saved = new ModelSelection(instance, driver, Model("github-copilot"), "");
        var folder = Directory.CreateTempSubdirectory("lc-opencode-search-source-");
        try
        {
            var database = Path.Combine(folder.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var anchor = store.CreateThread(projectId, "Fixture", "Saved exact model", saved);
            var location = folder.CreateSubdirectory("checkout").FullName;
            var key = ProjectConfiguration.SettingKey(projectId);
            var config = new ProjectConfiguration { Workspace = "local", DefaultModel = saved }.Serialize();
            store.WriteSetting("project.location:" + projectId, location);
            store.WriteSetting(key, config);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var vm = new MainWindowViewModel(store) { ActiveThread = anchor };
            var type = typeof(MainWindowViewModel);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            type.GetMethod("ApplyConfiguredProviders", hidden)!.Invoke(vm, null);
            var selection = type.GetMethod("CurrentSelection", hidden)!;
            ModelSelection? Dispatch() => selection.Invoke(vm, null) as ModelSelection;
            var project = vm.Projects.Single(item => item.Id == projectId);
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
                WaitFor(() => window.IsActive && start.IsEffectivelyVisible && start.IsEffectivelyEnabled && Dispatch() == saved,
                    "actual ordinary saved GitHub Copilot route is selected before opening a no-thread project draft");
                Click(window, start, 300);
                WaitFor(() => vm.ActiveThread is null && vm.IsNamedProjectDraft &&
                    ReferenceEquals(vm.DraftProject, project) && Dispatch() == saved && trigger.IsEffectivelyVisible,
                    "physical New opens same project's saved exact model before any conversation exists");
                Require(Durable(), "machine catalog, original durable thread, project and drafts remain exact");
                Click(window, trigger, 180);
                WaitFor(() => vm.IsModelPickerOpen && popup.IsOpen && search.IsFocused && ReferenceEquals(TopLevel.GetTopLevel(picker), window),
                    "actual same-window native picker opens");
                WaitFor(() => vm.PickerRows.Where(row => row.IsSection).Select(row => row.Label).SequenceEqual(sources.Select(source => source.Label)) &&
                    SectionRows().Select(row => ((PickerListEntry)row.DataContext!).Label).SequenceEqual(sources.Select(source => source.Label)),
                    "existing actual ordinary unflattened provider view mounts exact source section buttons");
                window.KeyTextInput(label);
                WaitFor(() => search.Text == label && vm.ModelSearch == label && vm.PickerModels.Count == 3 &&
                    vm.PickerRows.All(row => !row.IsSection) && Rows().Length == 3,
                    "actual physical search flattens all three same-name same-provider items");
                Require(vm.PickerModels.Select(row => row.Model.Id).ToHashSet(StringComparer.Ordinal).SetEquals(catalog.Select(model => model.Id)) &&
                    vm.PickerModels.All(row => row.IsSelectable && ReferenceEquals(row.Provider, provider) && row.DisplayName == label) &&
                    vm.PickerModels.Single(row => row.IsSelected).Model.Id == saved.ModelId &&
                    Rows().All(button => Labels(button).Contains(label, StringComparer.Ordinal)) && Dispatch() == saved && Durable(),
                    "exact three distinct full model IDs, visible identical names, same enabled instance and saved selection, no durable mutation");
                Console.WriteLine("Native OpenCode source search preflight: actual same-instance three same-title model rows, exact distinct catalog IDs, selected GitHub Copilot route and no durable mutation.");
                if (sources.All(source => !Labels(Row(source.Id)).Contains(source.Label, StringComparer.Ordinal)))
                    Console.WriteLine("Native OpenCode source search old outcome: flattened physical search rows have identical titles and no visible source labels.");
                Require(sources.All(source => Labels(Row(source.Id)).Contains(source.Label, StringComparer.Ordinal)),
                    "native OpenCode source search red: every duplicate visible row must distinguish its exact backend source");

                foreach (var source in sources)
                {
                    var row = Row(source.Id);
                    Require(AutomationProperties.GetName(row)?.Contains(source.Label, StringComparison.Ordinal) == true &&
                        AutomationProperties.GetName(row)?.Contains(label, StringComparison.Ordinal) == true,
                        "actual physical row exposes its title and exact backend source to accessibility");
                    row.BringIntoView();
                    WaitFor(() => window.InputHitTest(Center(row, window)) is Visual hit &&
                        (ReferenceEquals(hit, row) || row.IsVisualAncestorOf(hit)), "exact duplicate row owns physical pointer");
                    Click(window, row, 300);
                    var expected = saved with { ModelId = Model(source.Id) };
                    WaitFor(() => vm.IsModelPickerOpen && popup.IsOpen && search.IsFocused && Dispatch() == expected &&
                        vm.PickerModels.Single(row => row.IsSelected).Model.Id == expected.ModelId && ReferenceEquals(vm.SelectedProvider, provider),
                        "physical source-qualified row chooses exactly its own model ID and original provider instance");
                    Require(Durable() && Labels(Row(source.Id)).Contains(source.Label, StringComparer.Ordinal),
                        "no persisted project/thread/provider/attachment mutation, source label remains associated with real row");
                }
                Console.WriteLine("Native OpenCode source search selection: physical Anthropic, GitHub Copilot, OpenCode Zen each selects its exact catalog ID without route or durable mutation.");
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                WaitFor(() => !vm.IsModelPickerOpen && !popup.IsOpen, "physical Escape closes actual popup");
                Click(window, trigger, 180);
                WaitFor(() => vm.IsModelPickerOpen && popup.IsOpen && search.IsFocused && string.IsNullOrEmpty(search.Text) &&
                    vm.PickerRows.Any(row => row.IsSection) &&
                    SectionRows().Select(row => ((PickerListEntry)row.DataContext!).Label).SequenceEqual(sources.Select(source => source.Label)) &&
                    Rows().Any(row => row.DataContext is PickerModel model &&
                        model.Model.Id == Model("opencode") && model.IsSelected && Labels(row).Contains(label, StringComparer.Ordinal)),
                    "normal source sections and the actual selected OpenCode Zen model row are mounted after search closes");
                Require(vm.PickerRows.Where(row => row.IsSection).Select(row => row.Label).SequenceEqual(sources.Select(source => source.Label)) &&
                    Rows().All(row => !sources.Any(source => Labels(row).Contains(source.Label, StringComparer.Ordinal))) && Durable(),
                    "ordinary grouped picker remains unchanged, duplicate-search label is not repeated in source sections");
                Console.WriteLine("Native OpenCode source search accepted: literal backend labels distinguish same-title flattened native search rows; exact physical model identities and normal grouping preserved.");

                bool Durable() => reader.ListThreads().Count == 1 && reader.GetThread(anchor.ThreadId) is { Turns.Count: 0 } stored &&
                    stored.Selection == saved && reader.ReadSetting(key) == config && reader.ReadSetting("project.location:" + projectId) == location &&
                    reader.ReadSetting("providers.configured") == "[]" && vm.Providers.SequenceEqual(new[] { provider }) &&
                    reader.ReadComposerQueue().Count == 0 && reader.ReadProjectComposerDraft(projectId) is null &&
                    reader.ReadComposerDraft(anchor.ThreadId) is null or "" && input.Text is null or "";
                Button[] Rows() => picker.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("pickerRow") &&
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.DataContext is PickerModel).ToArray();
                Button[] SectionRows() => picker.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("pickerRow") &&
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.DataContext is PickerListEntry { IsSection: true } section &&
                    button.Content is string content && content == section.SectionLabel && button.Bounds.Width > 0 && button.Bounds.Height > 0).ToArray();
                Button Row(string id) => Rows().Single(button => ((PickerModel)button.DataContext!).Model.Id == Model(id));
                static string[] Labels(Button button) => ((Grid)button.GetVisualParent()!).GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible && text.Bounds.Width > 0 && text.Bounds.Height > 0)
                    .Select(text => text.Text ?? "").ToArray();
            }
            finally { window.Close(); type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null); }
        }
        finally { folder.Delete(recursive: true); }
    }
}
