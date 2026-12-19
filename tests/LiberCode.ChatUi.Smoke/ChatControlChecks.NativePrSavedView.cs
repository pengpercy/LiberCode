using System.Reflection;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePrSavedView()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "pr-views-fixture";
        const string preset = "Offline checked builds";
        const string data = """
            [
              {"number":1,"state":"OPEN","title":"Green build","statusCheckRollup":[{"status":"COMPLETED","conclusion":"SUCCESS"}]},
              {"number":2,"state":"OPEN","title":"Broken build","statusCheckRollup":[{"status":"COMPLETED","conclusion":"FAILURE"}]},
              {"number":3,"state":"OPEN","title":"Build running","statusCheckRollup":[{"status":"IN_PROGRESS"}]},
              {"number":4,"state":"OPEN","title":"No checks yet"}
            ]
            """;
        var root = Directory.CreateTempSubdirectory("lc-pr-saved-view-");
        var priorRepo = Environment.GetEnvironmentVariable("GH_REPO");
        var priorHost = Environment.GetEnvironmentVariable("GH_HOST");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Environment.SetEnvironmentVariable("GH_HOST", null);
            var db = Path.Combine(root.FullName, "fixture.db");
            string threadId;
            using (var init = new SqliteOrchestrationEngine(db))
            {
                init.WriteSetting("providers.enableUpdateChecks", "false");
                init.WriteSetting("providers.configured", "[]");
                init.WriteSetting("project.location:" + project, root.FullName);
                threadId = init.CreateThread(project, "Fixture", "Presets", Selection).ThreadId;
                init.WriteComposerDraft(threadId, "Unsent local draft.");
            }
            RunMount(save: true);
            RunMount(save: false);
            Console.WriteLine("Native PR saved view accepted: local name and exact two-filter snapshot survive a fresh owned mount.");

            void RunMount(bool save)
            {
                using var store = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                var thread = store.GetThread(threadId)!;
                var vm = new MainWindowViewModel(store) { ActiveThread = thread };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var reads = 0;
                var machine = new ProjectMachine("fixture", (directory, command, args, _, _, _) =>
                {
                    Require(directory == root.FullName, "only anonymous owned fixture PR data may be read");
                    if (command == "git" && args.SequenceEqual(["remote", "-v"]))
                        return Task.FromResult((0, "origin https://github.com/fixture/repo.git (fetch)", ""));
                    if (command == "git") return Task.FromResult((1, "", ""));
                    Require(command == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                        args.TakeLast(2).SequenceEqual(["--repo", "github.com/fixture/repo"]),
                        "the exact anonymous local snapshot is the only permitted PR read");
                    Interlocked.Increment(ref reads);
                    return Task.FromResult((0, data, ""));
                });
                typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, new GitHubSourceControlService(machine));

                var panel = new RightPanelTabs { DataContext = vm };
                var window = new Window { Width = 750, Height = 650, Content = panel };
                window.Show();
                window.Activate();
                try
                {
                    vm.SelectInspectorTabCommand.Execute("PR");
                    WaitFor(() => Volatile.Read(ref reads) > 0 && vm.IsRightPanelOpen && vm.IsPullRequestTab &&
                        vm.InspectorRecentPullRequests.Count == 4 && vm.SelectedPullRequest is { Number: 1 },
                        "real local PR load uses the validated fixture repository and returns four rows");
                    Button? back = null;
                    WaitFor(() => (back = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.BackToPullRequestListCommand))) is
                        { Bounds.Width: > 0, Bounds.Height: > 0 }, "mounted PR detail offers its real list-return action");
                    Click(window, back!);
                    WaitFor(() => vm.IsPullRequestListVisible && Rows().SequenceEqual([1, 2, 3, 4]),
                        "actual list returns to the ranked four exact PR rows");
                    var loaded = vm.InspectorRecentPullRequests.ToArray();
                    var query = panel.FindControl<TextBox>("PrListQuery")!;
                    var passing = panel.FindControl<CheckBox>("PassingPrChecksFilter")!;
                    Require(query.Focus() && query.IsFocused, "the actual PR query owns keyboard input");
                    window.KeyTextInput(save ? "build" : "Broken");
                    WaitFor(() => (save ? Rows().ToHashSet().SetEquals([1, 2, 3]) : Rows().SequenceEqual([2])) &&
                        passing.IsChecked == false, "the native local query changes without asking a provider or repo");
                    if (save)
                    {
                        Click(window, passing);
                        WaitFor(() => passing.IsChecked == true && Rows().SequenceEqual([1]),
                            "checks plus query show only the expected loaded passing PR");
                        Console.WriteLine("Native PR saved view preflight: real owned PR list and two exact live native filters are mounted.");
                    }
                    var priorReads = Volatile.Read(ref reads);
                    var button = panel.FindControl<Button>("PrSavedViewsButton");
                    Require(button is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true },
                        "W1179 red: the loaded native PR list offers a locally persisted saved view menu");
                    Click(window, button!);
                    if (save)
                    {
                        var name = PopupControl<TextBox>(button!, e => e.Name == "PrSavedViewName");
                        var saveButton = PopupControl<Button>(button!, e => e.Name == "SavePrCurrentViewButton");
                        Require(name.Focus() && name.IsFocused && TopLevel.GetTopLevel(name) is { } nameRoot,
                            "real saved-view name field owns focus in the opened popup");
                        TopLevel.GetTopLevel(name)!.KeyTextInput(preset);
                        WaitFor(() => name.Text == preset && saveButton.IsEffectivelyEnabled,
                            "actual name entry enables Save for the exact current snapshot");
                        ActivatePopup(saveButton);
                        WaitFor(() => store.ReadSetting("inspector.pullRequests.savedViews") is { Length: > 0 },
                            "the exact local settings write is available before closing the first mount");
                        Require(query.Text == "build" && passing.IsChecked == true && Rows().SequenceEqual([1]),
                            "saving current filters neither refetches nor changes their values");
                    }
                    else
                    {
                        var apply = PopupControl<Button>(button!, e => e.Classes.Contains("pr-saved-view-option") &&
                            AutomationProperties.GetName(e) == preset);
                        var projectedChanges = 0;
                        vm.PropertyChanged += (_, args) =>
                        {
                            if (args.PropertyName == nameof(MainWindowViewModel.VisibleInspectorPullRequests))
                                ++projectedChanges;
                        };
                        ActivatePopup(apply);
                        WaitFor(() => query.Text == "build" && passing.IsChecked == true && Rows().SequenceEqual([1]),
                            "physically applying the restored view replaces both filter values and restores the same loaded row");
                        Require(projectedChanges == 1, "one real saved view action publishes exactly one final list projection");
                    }
                    Require(Volatile.Read(ref reads) == priorReads && vm.InspectorRecentPullRequests.SequenceEqual(loaded) &&
                        vm.SelectedPullRequest is null && vm.ActiveThread?.ThreadId == threadId &&
                        store.GetThread(threadId)!.Turns.Count == 0 && store.ReadComposerDraft(threadId) == "Unsent local draft." &&
                        store.ReadComposerQueue().Count == 0,
                        "saving or applying affects only native list filters, no fetching, reselection, dispatch, or draft change");

                    int[] Rows() => panel.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.SelectPullRequestCommand) && b.CommandParameter is PullRequestItemViewModel)
                        .Select(b => ((PullRequestItemViewModel)b.CommandParameter!).Number).ToArray();
                }
                finally
                {
                    window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_REPO", priorRepo);
            Environment.SetEnvironmentVariable("GH_HOST", priorHost);
            root.Delete(recursive: true);
        }

        static T PopupControl<T>(Button trigger, Func<T, bool> predicate) where T : Control
        {
            T? found = null;
            WaitFor(() => trigger.Flyout is Flyout { Content: Control content } &&
                (found = content.GetVisualDescendants().Prepend(content).OfType<T>()
                    .SingleOrDefault(c => c.IsEffectivelyVisible && predicate(c))) is not null &&
                TopLevel.GetTopLevel(found) is not null, "exact expected control exists in the actually mounted PR saved-view flyout");
            return found!;
        }

        static void ActivatePopup(Button button)
        {
            Require(button.Focus() && button.IsFocused, "the real popup action receives native keyboard focus");
            var owner = TopLevel.GetTopLevel(button)!;
            owner.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            owner.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(125);
        }
    }
}
