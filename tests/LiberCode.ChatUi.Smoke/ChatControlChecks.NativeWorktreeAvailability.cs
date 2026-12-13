using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorktreeAvailability()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "plain-folder";
        const string branch = "feature/keep-my-base";
        const string prompt = "Keep this project draft";
        const string advanced = "Keep the advanced draft too";
        var root = Directory.CreateTempSubdirectory("libercode-worktree-availability-");
        var plain = root.CreateSubdirectory("plain");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "desktop.db"));
            var model = new ModelSelection("draft-offline", ProviderDriverKind.Claude, "fixture", "");
            var provider = new ProviderInstanceInfo(model.InstanceId, model.Driver, "Claude", "", true, true,
                [new(model.ModelId, "Sonnet", model.Driver, [], "")]);
            var origin = store.CreateThread(projectId, "Plain folder", "Existing conversation", model);
            store.WriteSetting("project.location:" + projectId, plain.FullName);
            store.WriteSetting(ProjectConfiguration.SettingKey(projectId),
                new ProjectConfiguration { DefaultModel = model, Workspace = "worktree" }.Serialize());
            var vm = new MainWindowViewModel(store) { ActiveThread = origin };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var window = new MainWindow { Width = 1440, Height = 920, DataContext = vm };
            try
            {
                window.Show();
                Pump(240);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var start = sidebar.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    AutomationProperties.GetName(b) is "新建会话" or "New conversation");
                Click(window, start, 350);
                Require(vm.IsProjectDraftOpen && vm.DraftProject?.Id == projectId && input.Focus(),
                    "new conversation starts in the selected local project");
                var options = vm.ComposerWorktreeOptions!;
                options.BaseBranch = branch;
                window.KeyTextInput(prompt);
                Pump(120);
                typeof(MainWindowViewModel).GetMethod("FlushComposerTextDraft", hidden)!.Invoke(vm, null);
                Reload(options);
                Require(options.UsesWorktree && options.BaseBranch == branch && input.Text == prompt &&
                    store.ReadProjectComposerDraft(projectId)?.Body == prompt, "the project default, branch and SQLite draft are established");
                Require(Warning(composer, "DraftWorktreeUnavailable"),
                    "The new-conversation page must explain an unavailable worktree before attempting a send.");
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                Require(send.IsEffectivelyEnabled && vm.SendPromptCommand.ExecutionTask is null, "the ordinary send route is ready");
                Click(window, send);
                Require(vm.SendPromptCommand.ExecutionTask is { IsCompletedSuccessfully: true } && vm.IsProjectDraftOpen &&
                    Warning(composer, "DraftWorktreeUnavailable") && options.UsesWorktree && options.BaseBranch == branch &&
                    input.Text == prompt && Unsent(), "send stops before worktree preparation, thread creation or provider dispatch");

                var trigger = composer.FindControl<Button>("DraftWorkspaceButton")!;
                Click(window, trigger);
                var flyout = (Flyout)trigger.Flyout!;
                var panel = (WorktreeDraftPanel)((ScrollViewer)flyout.Content!).Content!;
                var combo = panel.GetVisualDescendants().OfType<ComboBox>().Single();
                Require(flyout.IsOpen && Warning(panel, "WorktreeUnavailable") && NoWorktree(combo),
                    "the real workspace flyout does not offer a new unsupported worktree");
                combo.SelectedItem = options.WorkspaceModes.Single(choice => choice.Value == "local");
                Pump(100);
                flyout.Hide();
                Pump(100);
                Require(!options.UsesWorktree && options.BaseBranch == branch && !Warning(composer, "DraftWorktreeUnavailable") &&
                    input.Text == prompt && Unsent(), "only a deliberate current-checkout choice dismisses the guard without sending");

                Require(store.WriteNewThreadDraft(projectId, advanced, null,
                    new NewThreadDraftPreferences(plain.FullName, null, model, null, true, branch, false)) is not null,
                    "an independent advanced form has an explicit saved worktree and branch");
                vm.OpenNewThreadCommand.Execute(null);
                Pump(180);
                var restored = vm.NewThreadWorktreeOptions!;
                Reload(restored);
                var form = window.GetVisualDescendants().OfType<WorkspaceFlyout>().Single(x => x.IsEffectivelyVisible);
                var advancedPanel = form.GetVisualDescendants().OfType<WorktreeDraftPanel>().Single(x => x.IsEffectivelyVisible);
                var modes = advancedPanel.GetVisualDescendants().OfType<ComboBox>().Single();
                var create = form.GetVisualDescendants().OfType<Button>().Single(b => b.Command == vm.NewThreadCommand);
                Require(restored.WorkspaceMode?.Value == "worktree" && restored.BaseBranch == branch &&
                    modes.SelectedItem is ProjectSettingChoice { Value: "worktree" } && Warning(advancedPanel, "WorktreeUnavailable") &&
                    !create.IsEffectivelyEnabled && vm.NewThreadPrompt == advanced, "restored invalid choice stays visible and cannot create");
                vm.NewThreadCommand.Execute(null);
                Pump(120);
                Require(vm.IsNewThreadOpen && vm.NewThreadPrompt == advanced && Unsent() &&
                    store.ReadNewThreadDraft(projectId)?.Preferences is { WorkspaceOverride: true, BaseBranch: branch },
                    "direct command execution cannot bypass the guard or discard the saved worktree request");
                var local = restored.WorkspaceModes.Single(choice => choice.Value == "local");
                modes.SelectedItem = local;
                Pump(100);
                Require(ReferenceEquals(modes.SelectedItem, local) && restored.WorkspaceMode == local && NoWorktree(modes) &&
                    !Warning(advancedPanel, "WorktreeUnavailable") && create.IsEffectivelyEnabled && restored.BaseBranch == branch,
                    "the live ComboBox commits Current before the invalid item is removed, without resetting the branch");
                vm.CloseOverlayCommand.Execute(null);
                Require(store.ReadNewThreadDraft(projectId) is { Body: advanced, Preferences: { WorkspaceOverride: false, BaseBranch: branch } }
                    && Unsent(), "only the user's explicit mode change is persisted");

                var other = root.CreateSubdirectory("other");
                var test = new WorktreeDraftOptions(new ProjectOption("other", "Other", "local", other.FullName),
                    () => null, () => null, _ => null);
                Reload(test);
                Require(!Offers(test), "plain secondary folder confirmed");
                File.WriteAllText(Path.Combine(other.FullName, "t3.json"), "{");
                Reload(test);
                Require(Offers(test) && test.Status.Length != 0, "invalid project metadata is not evidence of absence");
                File.WriteAllText(Path.Combine(other.FullName, "t3.json"), """{"worktreeLayout":{"create":"never-run"}}""");
                Reload(test);
                Require(Offers(test) && test.Status.Length == 0, "a custom layout may own its own worktree creation");
                // The selected thread changes, but the project and its local-mode options
                // remain cached. A synthetic child marker exercises passive discovery only.
                vm.SelectThreadCommand.Execute(origin);
                Pump(200);
                Require(vm.ActiveThread?.ThreadId == origin.ThreadId && !Offers(options) &&
                    options.WorkspaceMode?.Value == "local", "the inactive project holds a confirmed negative and Current");
                var package = plain.CreateSubdirectory("package");
                var marker = package.CreateSubdirectory(".git");
                Click(window, start, 200);
                for (var i = 0; i < 300 && options.Repositories.Count == 0; i++) Pump(20);
                Require(vm.IsProjectDraftOpen && ReferenceEquals(vm.ComposerWorktreeOptions, options) &&
                    options.Repositories is [{ Path: var found }] && found == package.FullName && Offers(options) &&
                    options.WorkspaceMode?.Value == "local" && options.BaseBranch == branch && input.Text == prompt,
                    "revisiting the same draft refreshes hidden worktrees without changing Current, the branch or the prompt");
                Click(window, trigger);
                Require(flyout.IsOpen && !NoWorktree(combo) && combo.SelectedItem is ProjectSettingChoice { Value: "local" } &&
                    !Warning(panel, "WorktreeUnavailable") && !Warning(composer, "DraftWorktreeUnavailable"),
                    "the refreshed workspace menu offers independent worktrees again without selecting one");
                flyout.Hide();
                Require(Unsent(withChild: true) && Directory.EnumerateFileSystemEntries(plain.FullName).SequenceEqual([package.FullName]) &&
                    Directory.EnumerateFileSystemEntries(package.FullName).SequenceEqual([marker.FullName]) &&
                    !marker.EnumerateFileSystemInfos().Any(), "the marker remains empty; no setup, Git writes or send");

                bool Unsent(bool withChild = false) => vm.ActiveThread is null && store.ListThreads() is [{ Turns.Count: 0 }] &&
                    store.ListManagedWorktrees(projectId).Count == 0 && store.ReadComposerQueue().Count == 0 &&
                    store.ReadProjectComposerDraft(projectId)?.Body == prompt &&
                    (withChild || !Directory.EnumerateFileSystemEntries(plain.FullName).Any());
            }
            finally { window.Close(); Close(vm); }
        }
        finally { root.Delete(recursive: true); }

        static bool Offers(WorktreeDraftOptions owner) => owner.WorkspaceModes.Any(mode => mode.Value == "worktree");
        static bool NoWorktree(ComboBox combo) => !combo.Items.OfType<ProjectSettingChoice>().Any(choice => choice.Value == "worktree");
        static bool Warning(Control parent, string name) => parent.GetVisualDescendants().OfType<TextBlock>().Any(text =>
            text.Name == name && text.IsEffectivelyVisible && text.Text?.Contains("Git", StringComparison.Ordinal) == true);
        static void Reload(WorktreeDraftOptions owner)
        {
            var task = (Task)typeof(WorktreeDraftOptions).GetMethod("LoadAsync", hidden)!.Invoke(owner, [CancellationToken.None])!;
            for (var i = 0; i < 300 && !task.IsCompleted; i++) Pump(20);
            Require(task.IsCompletedSuccessfully, "bounded discovery finished for the exact owner");
            Pump(100);
        }
    }
}
