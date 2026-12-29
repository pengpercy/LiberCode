using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    // Frozen modelSelection.test.ts:353, exact saved optionless existing
    // ordinary local Claude thread. No provider execution or wire request.
    internal static void NativeSavedClaudeOptionless()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string instance = "claudeAgent", modelId = "claude-opus-5-5", projectId = "fixture-project";
        const ProviderDriverKind driver = ProviderDriverKind.Claude;
        var optionless = new ModelSelection(instance, driver, modelId, "");
        var medium = optionless with { Effort = "medium" };
        var high = optionless with { Effort = "high" };
        var unsupported = optionless with { Effort = "obsolete" };
        var otherOption = optionless with { ContextWindow = "200k" };
        var folder = Directory.CreateTempSubdirectory("lc-saved-claude-optionless-");
        try
        {
            var database = Path.Combine(folder.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var blank = store.CreateThread(projectId, "Fixture", "Saved optionless", optionless);
            var explicitMedium = store.CreateThread(projectId, "Fixture", "Saved medium", medium);
            var invalid = store.CreateThread(projectId, "Fixture", "Saved obsolete nonempty", unsupported);
            var context = store.CreateThread(projectId, "Fixture", "Saved context option", otherOption);
            var completed = store.CreateThread(projectId, "Fixture", "Previously completed blank", optionless);
            store.AppendTurn(completed.ThreadId, "Synthetic history", "Existing reply", optionless);
            var fork = store.ForkThread(completed.ThreadId, "Inherited saved history");
            var location = folder.CreateSubdirectory("checkout").FullName;
            var key = ProjectConfiguration.SettingKey(projectId);
            var configuration = new ProjectConfiguration { DefaultModel = high, Workspace = "local" }.Serialize();
            store.WriteSetting("project.location:" + projectId, location);
            store.WriteSetting(key, configuration);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var type = typeof(MainWindowViewModel);
            var vm = new MainWindowViewModel(store) { ActiveThread = explicitMedium };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var descriptor = new ModelDescriptor(modelId, "Claude Opus 5.5", driver, ["medium", "high"], "medium");
            var provider = new ProviderInstanceInfo(instance, driver, "Offline Claude", "", true, true, [descriptor]);
            var inventory = type.GetProperty(nameof(MainWindowViewModel.Providers))!;
            var apply = type.GetMethod("ApplyConfiguredProviders", hidden)!;
            var selection = type.GetMethod("CurrentSelection", hidden)!;
            var localVisit = type.GetMethod("LocalThreadVisit", hidden)!;
            ModelSelection? Dispatch() => selection.Invoke(vm, null) as ModelSelection;
            void Catalog(ProviderInstanceInfo available)
            {
                inventory.SetValue(vm, new[] { available });
                apply.Invoke(vm, null);
            }
            Catalog(provider);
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
                WaitFor(() => vm.ActiveThread?.ThreadId == explicitMedium.ThreadId &&
                    start.IsEffectivelyVisible && start.IsEffectivelyEnabled && TriggerReady() && Dispatch() == medium,
                    "existing explicit medium and native saved local project are mounted");
                Require(Durable() && descriptor.DefaultEffort == "medium" && project.Configuration.DefaultModel == high,
                    "exact saved blank, saved medium, unsupported nonempty and project high are independently durable");
                Click(window, start, 300);
                WaitFor(() => vm.ActiveThread is null && vm.IsProjectDraftOpen && ReferenceEquals(vm.DraftProject, project) &&
                    TriggerReady() && Dispatch() == high,
                    "actual physical New conversation owns same project's high default before existing-thread selection");
                Require(Durable(), "pre-thread high default does not rewrite any saved thread");
                Open(blank);
                Require(localVisit.Invoke(vm, [vm.ActiveThread]) is not null && vm.ActiveThread?.Selection == optionless &&
                    vm.SelectedProvider?.InstanceId == instance && vm.SelectedModel?.Id == modelId && Durable(),
                    "physical sidebar returned exact unique ordinary local saved optionless owner and same known catalog");
                Console.WriteLine("Native saved Claude optionless preflight: actual existing saved blank local thread, same model medium catalog default, previous high project draft, no provider execution.");
                if (Dispatch() == medium)
                    Console.WriteLine("Native saved Claude optionless old outcome: catalog medium replaced the exact durable blank effort.");
                Require(Dispatch() == optionless && vm.SelectedEffort == "",
                    "native saved Claude optionless red: exact saved blank effort must not inherit catalog default");

                // An ordinary known-catalog refresh is still a restoration of
                // the same durable thread, not an explicit model/effort edit.
                Catalog(provider with { Models = [descriptor with { Label = "Claude Opus 5.5 refreshed" }] });
                WaitFor(() => TriggerReady() && vm.SelectedModel?.Label == "Claude Opus 5.5 refreshed" &&
                    Dispatch() == optionless && vm.SelectedEffort == "", "known catalog refresh preserves exact saved optionless dispatch");
                Require(Durable(), "refresh did not rewrite saved preference or provider request");
                Catalog(provider with { Models = [descriptor with { ContextWindows = ["200k"] }] });
                Open(context);
                Require(Dispatch() == (medium with { ContextWindow = "200k" }) &&
                    vm.ActiveThread?.Selection == otherOption && Durable(),
                    "non-optionless saved context selection still uses existing default effort and retains context");
                Open(completed);
                Require(Dispatch() == medium && vm.ActiveThread is { Status: ThreadStatus.Completed, Turns.Count: 1 } &&
                    Durable(), "previously started completed blank thread retains pre-existing default effort behavior");
                Open(fork);
                Require(Dispatch() == medium && vm.ActiveThread is { ForkedFrom: not null, Turns.Count: 1 } &&
                    Durable(), "inherited fork blank selection retains pre-existing default effort behavior");
                Catalog(provider);
                Open(invalid);
                Require(Dispatch() == medium && vm.ActiveThread?.Selection == unsupported && Durable(),
                    "unsupported nonempty saved effort still uses the existing validated fallback without rewriting it");
                Open(explicitMedium);
                Require(Dispatch() == medium && vm.SelectedEffort == "medium" && Durable(),
                    "explicit saved medium dispatch remains unchanged");
                Click(window, start, 300);
                WaitFor(() => vm.ActiveThread is null && vm.IsProjectDraftOpen && Dispatch() == high && TriggerReady(),
                    "actual new project composer still receives explicit saved high default");
                Open(blank);
                Require(Dispatch() == optionless && vm.SelectedEffort == "" && Durable(),
                    "second physical return restores blank again without applying project or catalog default");
                Console.WriteLine("Native saved Claude optionless controls: exact blank refresh/physical return, completed and inherited fork defaults, non-optionless context, unsupported nonempty fallback and explicit medium/new project high unchanged; SQLite unchanged.");
                // A deliberate explicit effort edit still follows the
                // unmodified picker command and normal durable save path.
                Click(window, trigger, 220);
                var popup = composer.FindControl<Popup>("ModelPopup")!;
                var picker = composer.FindControl<ProviderModelPicker>("ModelPicker")!;
                Button? effortRow = null;
                WaitFor(() => vm.IsModelPickerOpen && popup.IsOpen &&
                    (effortRow = picker.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                        button.DataContext is PickerEffort { Value: "high" })) is not null,
                    "actual high effort action is visible on the same restored optionless model");
                var chosen = effortRow!;
                chosen.BringIntoView();
                WaitFor(() => window.InputHitTest(Center(chosen, window)) is Visual hit &&
                    (ReferenceEquals(hit, chosen) || chosen.IsVisualAncestorOf(hit)),
                    "physical explicit effort action owns pointer");
                Click(window, chosen, 300);
                WaitFor(() => Dispatch() == high && reader.GetThread(blank.ThreadId)?.Selection == high,
                    "explicit high effort actual picker selection persists through existing command");
                Require(reader.GetThread(explicitMedium.ThreadId)?.Selection == medium &&
                    reader.GetThread(invalid.ThreadId)?.Selection == unsupported && reader.ReadSetting(key) == configuration &&
                    reader.GetThread(context.ThreadId)?.Selection == otherOption &&
                    reader.GetThread(completed.ThreadId) is { Turns.Count: 1 } completedControl && completedControl.Selection == optionless &&
                    reader.GetThread(fork.ThreadId) is { Turns.Count: 1 } forkControl && forkControl.Selection == optionless &&
                    reader.GetThread(blank.ThreadId) is { Turns.Count: 0 } && reader.ReadComposerQueue().Count == 0,
                    "only explicit edit updates exact target selection; no provider execution or unrelated preference write");
                Console.WriteLine("Native saved Claude optionless explicit edit: physical high effort writes only exact selected thread after prior blank proof.");
                Console.WriteLine("Native saved Claude optionless accepted: exact existing local Claude optionless selection survives real sidebar restore without catalog or project effort inheritance.");

                bool TriggerReady() => trigger.IsEffectivelyVisible && trigger.GetVisualDescendants().OfType<TextBlock>()
                    .Any(label => label.IsEffectivelyVisible && label.Text == vm.ActiveModelTriggerLabel);
                bool Durable() =>
                    reader.ListThreads().Count == 6 && reader.GetThread(blank.ThreadId) is { Turns.Count: 0 } blankSaved &&
                    blankSaved.Selection == optionless && reader.GetThread(explicitMedium.ThreadId) is { Turns.Count: 0 } mediumSaved &&
                    mediumSaved.Selection == medium && reader.GetThread(invalid.ThreadId) is { Turns.Count: 0 } invalidSaved &&
                    invalidSaved.Selection == unsupported && reader.GetThread(context.ThreadId) is { Turns.Count: 0 } contextSaved &&
                    contextSaved.Selection == otherOption && reader.GetThread(completed.ThreadId) is { Turns.Count: 1, Status: ThreadStatus.Completed } completedSaved &&
                    completedSaved.Selection == optionless && reader.GetThread(fork.ThreadId) is { Turns.Count: 1, ForkedFrom: not null } forkSaved &&
                    forkSaved.Selection == optionless && reader.ReadSetting(key) == configuration &&
                    reader.ReadSetting("project.location:" + projectId) == location && reader.ReadComposerQueue().Count == 0 &&
                    reader.ReadProjectComposerDraft(projectId) is null &&
                    reader.ReadComposerDraft(blank.ThreadId) is null or "" &&
                    reader.ReadComposerDraft(explicitMedium.ThreadId) is null or "" &&
                    reader.ReadComposerDraft(invalid.ThreadId) is null or "" && input.Text is null or "";
                void Open(ThreadRecord owner)
                {
                    Button? row = null;
                    WaitFor(() => (row = sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Classes.Contains("threadRow") &&
                        button.DataContext is ThreadRow data && data.Thread.ThreadId == owner.ThreadId)) is not null,
                        "previously persisted sidebar owner is mounted");
                    var target = row!;
                    target.BringIntoView();
                    WaitFor(() => window.InputHitTest(Center(target, window)) is Visual hit &&
                        (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit)), "actual owner row owns physical click");
                    Click(window, target, 300);
                    WaitFor(() => vm.ActiveThread?.ThreadId == owner.ThreadId && !vm.IsProjectDraftOpen && TriggerReady(),
                        "physical sidebar selects exact ordinary persisted conversation");
                }
            }
            finally { window.Close(); type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null); }
        }
        finally { folder.Delete(recursive: true); }
    }
}
