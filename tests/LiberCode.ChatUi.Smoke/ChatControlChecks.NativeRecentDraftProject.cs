using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // useHandleNewThread.test.ts:381, with one local desktop and no remote projects.
    internal static void NativeRecentDraftProject()
    {
        const string first = "a-checkout", chosen = "b-checkout", scoped = "c-checkout";
        const string prompt = "Unsent in the second project";
        var root = Directory.CreateTempSubdirectory("recent-draft-project-");
        try
        {
            var database = Path.Combine(root.FullName, "desktop.db");
            using (var seed = new SqliteOrchestrationEngine(database))
            {
                foreach (var id in new[] { first, chosen, scoped })
                    seed.WriteSetting("project.location:" + id, root.CreateSubdirectory(id).FullName);
                seed.WriteSetting(ProjectConfiguration.SettingKey(first), new ProjectConfiguration { Pinned = true }.Serialize());
            }

            Visit((store, vm, window, composer, input) =>
            {
                Require(vm.DraftProject?.Id == first && vm.AvailableProjects[0].Id == first,
                    "the first cold launch uses the existing pinned project order");
                var trigger = composer.FindControl<Button>("DraftProjectTrigger")!;
                Click(window, trigger, 140);
                var item = trigger.ContextMenu!.Items.OfType<MenuItem>().Single(entry =>
                    entry.DataContext is ProjectOption project && project.Id == chosen);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                trigger.ContextMenu.Close();
                Pump(240);
                Require(vm.DraftProject?.Id == chosen && input.Focus(), "the real project picker opens the second local checkout");
                window.KeyTextInput(prompt);
                Pump(140);
                Require(input.Text == prompt && vm.ComposerText == prompt && vm.DraftProject?.Id == chosen,
                    "the chosen editor and draft receive the typed text before the real close flush");
            });

            Visit((store, vm, window, composer, input) =>
            {
                var savedChosen = store.ReadProjectComposerDraft(chosen)?.Body == prompt;
                Require(vm.AvailableProjects[0].Id == first && savedChosen && store.ReadProjectComposerDraft(first) is null,
                    "the original first choice and the separate saved draft both still exist");
                var selectedFirst = vm.DraftProject?.Id == first;
                var selectedChosen = vm.DraftProject?.Id == chosen;
                Require(selectedChosen && !selectedFirst,
                    $"cold New conversation target: selectedFirst={selectedFirst}, selectedChosen={selectedChosen}, savedChosen={savedChosen}");
                Require(input.Text == prompt && composer.FindControl<Button>("DraftProjectTrigger")!.IsEffectivelyVisible,
                    "the restored local project displays its own unsent draft");
                Click(window, window.FindControl<WorkspaceSidebar>("Sidebar")!.FindControl<Button>("NewConversationButton")!, 220);
                Require(vm.DraftProject?.Id == chosen && input.Text == prompt, "New preserves the visible project and unsent text");
                store.WriteSetting(SidebarProjectScope.SettingKey, scoped);
            });

            Visit((store, vm, window, composer, input) =>
            {
                Require(vm.DraftProject?.Id == scoped && string.IsNullOrEmpty(input.Text) &&
                    store.ReadProjectComposerDraft(chosen)?.Body == prompt, "a saved single-project scope takes precedence without moving text");

                // Another desktop moves A after this chooser has already captured A's old registration.
                var trigger = composer.FindControl<Button>("DraftProjectTrigger")!;
                Click(window, trigger, 140);
                var item = trigger.ContextMenu!.Items.OfType<MenuItem>().Single(entry =>
                    entry.DataContext is ProjectOption project && project.Id == first);
                using var peer = new SqliteOrchestrationEngine(database);
                var moved = root.CreateSubdirectory("moved").FullName;
                peer.WriteSetting("project.location:" + first, moved);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                trigger.ContextMenu.Close();
                Pump(220);
                Require(vm.DraftProject is { Id: first } target && target.Location != moved &&
                    peer.ReadSetting("desktop.new-conversation.local-project") == chosen &&
                    peer.ReadProjectComposerDraft(chosen)?.Body == prompt,
                    "the stale picker cannot replace the valid recent target or move its unsent draft");
                peer.WriteSetting("project.location:" + first, Path.Combine(root.FullName, first));
                store.WriteSetting(SidebarProjectScope.SettingKey, "");
                store.WriteSetting(ProjectConfiguration.SettingKey(chosen), new ProjectConfiguration { Archived = true }.Serialize());
            });
            Visit((store, vm, _, _, input) =>
            {
                Require(vm.DraftProject?.Id == first && string.IsNullOrEmpty(input.Text) &&
                    !vm.AvailableProjects.Any(project => project.Id == chosen) && store.ReadProjectComposerDraft(chosen)?.Body == prompt,
                    "an archived preference falls back without revealing or transferring its text");
                store.WriteSetting(ProjectConfiguration.SettingKey(chosen), new ProjectConfiguration().Serialize());
            });
            Visit((store, vm, _, _, input) =>
            {
                Require(vm.DraftProject?.Id == chosen && input.Text == prompt,
                    "neither automatic scope nor archive fallback replaced the last explicit project");
            });
            // Remove only the synthetic fixture registration while the desktop is closed.
            using (var cleanup = new SqliteOrchestrationEngine(database)) cleanup.DeleteProject(chosen);
            string? scratch = null;
            Visit((store, vm, window, composer, input) =>
            {
                Require(vm.DraftProject?.Id == first && string.IsNullOrEmpty(input.Text) &&
                    !store.ReadProjectLocations().ContainsKey(chosen), "a removed entry is not recreated");
                Click(window, composer.FindControl<Button>("StartScratchButton")!, 240);
                Require(vm.IsScratchDraft && input.Focus(), "the real No project action still owns an independent draft");
                scratch = vm.DraftProject!.Id;
                window.KeyTextInput("Scratch only");
                Pump(140);
                Require(input.Text == "Scratch only" && vm.ComposerText == input.Text, "the scratch editor owns the new text");
            });
            Visit((store, vm, _, composer, input) =>
            {
                Require(vm.IsScratchDraft && vm.DraftProject?.Id == scratch && input.Text == "Scratch only" &&
                    scratch is not null && store.ReadProjectComposerDraft(scratch)?.Body == "Scratch only" &&
                    composer.FindControl<Button>("ScratchProjectTrigger")!.IsEffectivelyVisible &&
                    store.ReadProjectComposerDraft(first) is null && store.ReadProjectComposerDraft(scoped) is null,
                    "a valid explicit No project survives restart, with neither named project receiving its text");
            });

            void Visit(Action<SqliteOrchestrationEngine, MainWindowViewModel, MainWindow, Composer, TextBox> inspect)
            {
                const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                using var store = new SqliteOrchestrationEngine(database);
                var vm = new MainWindowViewModel(store);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var window = new MainWindow { Width = 1200, Height = 780, DataContext = vm };
                try
                {
                    window.Show();
                    Pump(260);
                    var composer = window.FindControl<Composer>("ChatComposer")!;
                    var input = composer.FindControl<TextBox>("MessageInput")!;
                    Require(vm.ActiveThread is null && vm.IsProjectDraftOpen && !vm.IsOverlayOpen &&
                        input.IsEffectivelyVisible, "the unsent native composer is mounted without an existing conversation");
                    inspect(store, vm, window, composer, input);
                    Require(store.ListThreads().Count == 0 && store.ReadComposerQueue().Count == 0,
                        "project selection never creates a conversation, queues a prompt or sends it");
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
