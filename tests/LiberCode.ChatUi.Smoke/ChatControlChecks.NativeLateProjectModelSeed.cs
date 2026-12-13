using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // composerDraftStore.test.ts:1432, local project draft and a real started SQLite thread.
    internal static void NativeLateProjectModelSeed()
    {
        const string project = "late-project", draft = "Unsent project text", body = "Unsent thread text";
        const ProviderDriverKind driver = ProviderDriverKind.Codex;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var seed = new ModelSelection("local-seed", driver, "gpt-5.4", "high");
        var original = seed with { ModelId = "gpt-5.3-codex", Effort = "low" };
        var manual = new ModelSelection("peer", driver, "manual", "low");
        var first = new ModelDescriptor(original.ModelId, "Original", driver, ["low", "high"], "high");
        var preferred = new ModelDescriptor(seed.ModelId, "Preferred", driver, ["low", "high"], "low");
        var ready = new ProviderInstanceInfo(seed.InstanceId, driver, "Offline", "", true, true, [first, preferred]);
        var loading = ready with { IsAvailable = false, IsAuthenticated = false, Models = [] };
        var peer = new ProviderInstanceInfo(manual.InstanceId, driver, "Peer", "", true, true,
            [new("fallback", "Fallback", driver, ["low"], "low"), new(manual.ModelId, "Manual", driver, ["low"], "low")]);
        var root = Directory.CreateTempSubdirectory("late-project-model-");
        try
        {
            var path = Path.Combine(root.FullName, "local.db");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("project.location:" + project, root.CreateSubdirectory(project).FullName);
            store.WriteSetting(ProjectConfiguration.SettingKey(project), new ProjectConfiguration { DefaultModel = seed }.Serialize());
            store.WriteProjectComposerDraft(project, draft, null);
            Visit(null);
            var thread = store.CreateThread(project, "Fixture", "Started", original);
            var history = store.AppendTurn(thread.ThreadId, "Past request", "Past response", original);
            store.WriteComposerDraft(thread.ThreadId, body);
            Visit(thread.ThreadId);
            using var check = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var saved = check.GetThread(thread.ThreadId)!;
            Require(saved.Selection == seed && saved.Turns.Single().TurnId == history.TurnId &&
                saved.Turns.Single().ModelLabel == history.ModelLabel && saved.Turns.Single().AssistantMarkdown == history.AssistantMarkdown &&
                check.ReadComposerDraft(thread.ThreadId) == body &&
                check.ReadProjectComposerDraft(project)?.Body == draft && check.ReadComposerQueue().Count == 0 &&
                check.ListThreads().Count == 1 && check.ReadSetting("providers.configured") is null,
                "only the explicit pick changed thread metadata; both drafts, history and empty queue survive restart");
            Console.WriteLine("Late project model: seed high, manual override, missing seed, started low, explicit high.");

            void Visit(string? started)
            {
                var vm = new MainWindowViewModel(store);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                // Feed only metadata into the same callback as a completed catalog probe.
                var publish = (Action<IReadOnlyList<ProviderInstanceInfo>>)typeof(SettingsViewModel)
                    .GetField(nameof(SettingsViewModel.ProvidersChanged), hidden)!.GetValue(vm.Settings)!;
                var window = new MainWindow { Width = 1220, Height = 820, DataContext = vm };
                try
                {
                    window.Show();
                    Pump(260);
                    var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                    var composer = window.FindControl<Composer>("ChatComposer")!;
                    var input = composer.FindControl<TextBox>("MessageInput")!;
                    var trigger = composer.FindControl<Button>("ModelPickerButton")!;
                    if (started is null)
                    {
                        Require(vm.IsNamedProjectDraft && input.Text == draft && vm.DraftProject?.Configuration.DefaultModel == seed,
                            "the project draft mounts before its model catalog exists");
                        Load(loading);
                        Load(ready);
                        Require(Shows(seed) && input.Text == draft && store.ListThreads().Count == 0,
                            "late catalog must restore the project seed and high effort instead of the first available model");
                        Load(ready);
                        Require(Shows(seed), "repeated catalog refresh retains the seeded options");
                        return;
                    }

                    OpenLoadingDraft();
                    Pick(manual);
                    Load(ready);
                    Load(ready);
                    Require(Shows(manual), "metadata arriving after a manual draft pick cannot take it back");
                    BackToStarted();
                    OpenLoadingDraft();
                    Load(ready with { Models = [first] });
                    Require(vm.SelectedModel?.Id != seed.ModelId, "an absent seed never becomes selectable");
                    Load(ready);
                    Require(vm.SelectedModel?.Id != seed.ModelId, "a completed omission retires the pending seed");
                    BackToStarted();
                    OpenLoadingDraft();
                    BackToStarted();
                    Load(ready);
                    Load(ready);
                    Require(Shows(original) && input.Text == body && store.GetThread(started)!.Selection == original &&
                        !store.GetEvents(started).Any(e => e.EventType == "thread.model_switched"),
                        "a late project seed cannot replace a started conversation's original model and low effort");
                    Pick(seed);
                    Load(ready);
                    Require(Shows(seed) && store.GetThread(started)!.Selection == seed && input.Text == body,
                        "an explicit native model and effort selection overrides the started thread");

                    void Load(ProviderInstanceInfo owner)
                    {
                        publish([peer, owner]);
                        Pump(100);
                    }

                    void OpenLoadingDraft()
                    {
                        Load(loading);
                        Click(window, sidebar.FindControl<Button>("NewConversationButton")!, 280);
                        Require(vm.IsNamedProjectDraft && input.Text == draft && vm.DraftProject?.Id == project,
                            "New opens the original draft while the project provider is loading");
                    }

                    void BackToStarted()
                    {
                        Pump(520);
                        Click(window, sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                            button.DataContext is ThreadRow row && row.Thread.ThreadId == started), 260);
                        Require(vm.ActiveThread?.ThreadId == started && input.Text == body,
                            "the sidebar returns to the existing conversation and its separate text");
                    }

                    bool Shows(ModelSelection choice) => vm.SelectedProvider?.InstanceId == choice.InstanceId &&
                        vm.SelectedModel?.Id == choice.ModelId && vm.SelectedEffort == choice.Effort &&
                        trigger.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                            t.IsEffectivelyVisible && t.Text == vm.ActiveModelTriggerLabel);

                    void Pick(ModelSelection choice)
                    {
                        Click(window, trigger, 220);
                        var picker = composer.FindControl<ProviderModelPicker>("ModelPicker")!;
                        picker.FindControl<TextBox>("ModelSearchField")!.Text = choice.ModelId;
                        Pump(130);
                        var row = picker.GetVisualDescendants().OfType<Button>().Single(button =>
                            button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Classes.Contains("slideOption") &&
                            button.DataContext is PickerModel model && model.Model.Id == choice.ModelId &&
                            model.Provider.InstanceId == choice.InstanceId);
                        row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Pump(130);
                        if (vm.SelectedEffort != choice.Effort)
                        {
                            var effort = picker.GetVisualDescendants().OfType<Button>().Single(button =>
                                button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                                button.DataContext is PickerEffort option && option.Value == choice.Effort);
                            effort.Command!.Execute(effort.CommandParameter);
                        }
                        vm.IsModelPickerOpen = false;
                        Pump(160);
                        Require(Shows(choice), "the visible native picker committed the chosen model and effort");
                    }
                }
                finally
                {
                    window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
