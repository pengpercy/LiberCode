using System.Text;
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
    internal static void NativePrSavedViewManagement()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "pr-views-fixture";
        const string first = "Review queue", sibling = "My PRs", renamed = "Ready to review";
        const string settingKey = "inspector.pullRequests.savedViews";
        string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        var firstRecord = $"{Encode(first)}\t{Encode("build")}\t1";
        var renamedRecord = $"{Encode(renamed)}\t{Encode("build")}\t1";
        var siblingRecord = $"{Encode(sibling)}\t{Encode("Broken")}\t0";
        var initialRecords = $"v1\n{firstRecord}\n{siblingRecord}";
        const string data = """
            [
              {"number":1,"state":"OPEN","title":"Green build","statusCheckRollup":[{"status":"COMPLETED","conclusion":"SUCCESS"}]},
              {"number":2,"state":"OPEN","title":"Broken build","statusCheckRollup":[{"status":"COMPLETED","conclusion":"FAILURE"}]},
              {"number":3,"state":"OPEN","title":"Build running","statusCheckRollup":[{"status":"IN_PROGRESS"}]},
              {"number":4,"state":"OPEN","title":"No checks yet"}
            ]
            """;
        var root = Directory.CreateTempSubdirectory("lc-pr-saved-view-management-");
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
                // As in the frozen case, start with exactly two durable views.
                init.WriteSetting(settingKey, initialRecords);
            }
            RunMount(manage: true);
            RunMount(manage: false);
            Console.WriteLine("Native PR view management accepted: duplicate refusal, trimmed rename, exact removal and preserved sibling.");

            void RunMount(bool manage)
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
                    var priorReads = Volatile.Read(ref reads);
                    var trigger = panel.FindControl<Button>("PrSavedViewsButton")!;
                    Require(trigger.IsEffectivelyEnabled && trigger.IsEffectivelyVisible,
                        "verified local PR list offers its existing saved view entrance");
                    Click(window, trigger);
                    if (manage)
                    {
                        var applyFirst = PopupControl<Button>(trigger, e => e.Classes.Contains("pr-saved-view-option") &&
                            AutomationProperties.GetName(e) == first);
                        ActivatePopup(applyFirst);
                        WaitFor(() => query.Text == "build" && passing.IsChecked == true && Rows().SequenceEqual([1]),
                            "the existing native feature applies the first exact persisted view");
                        Click(window, trigger);
                        WaitFor(() => Options().Select(AutomationProperties.GetName).ToHashSet().SetEquals([first, sibling]),
                            "real owned popup mounts the two exact independently persisted views before testing management");
                        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                        Require(observer.ReadSetting(settingKey) == initialRecords,
                            "the mounted fixture obtained both exact original durable records");
                        Console.WriteLine("Native PR saved view management preflight: two exact saved options mounted, first applies its real filter.");
                        var menu = (trigger.Flyout as Flyout)?.Content as Control;
                        var edit = menu?.GetVisualDescendants().OfType<Button>().SingleOrDefault(c =>
                            c.Name == "ManagePrSavedViewsButton" && c.IsEffectivelyVisible && c.IsEffectivelyEnabled);
                        Require(edit is not null, "W1180 red: the owned saved view popup offers real local rename and remove management");
                        ActivatePopup(edit!);
                        var renameAction = PopupControl<Button>(trigger, e => e.Classes.Contains("pr-saved-view-rename") &&
                            AutomationProperties.GetName(e)?.Contains(first, StringComparison.Ordinal) == true);
                        ActivatePopup(renameAction);
                        var renameInput = PopupControl<TextBox>(trigger, e => e.Name == "PrSavedViewRenameName");
                        Require(renameInput.Text == first, "actual rename editor is prefilled for only the exact chosen preset");
                        ReplaceText(renameInput, sibling);
                        ActivatePopup(PopupControl<Button>(trigger, e => e.Name == "ConfirmPrSavedViewRenameButton"));
                        Require(renameInput.IsEffectivelyVisible && observer.ReadSetting(settingKey) == initialRecords &&
                            Rows().SequenceEqual([1]) && query.Text == "build" && passing.IsChecked == true,
                            "duplicate rename keeps the exact original bytes and does not leave the active editor or change filters");
                        ReplaceText(renameInput, $"  {renamed}  ");
                        ActivatePopup(PopupControl<Button>(trigger, e => e.Name == "ConfirmPrSavedViewRenameButton"));
                        WaitFor(() => observer.ReadSetting(settingKey) == $"v1\n{renamedRecord}\n{siblingRecord}",
                            "exact trimmed name replaces the selected first row while side filters and sibling bytes persist");
                        var remove = PopupControl<Button>(trigger, e => e.Classes.Contains("pr-saved-view-remove") &&
                            AutomationProperties.GetName(e)?.Contains(renamed, StringComparison.Ordinal) == true);
                        ActivatePopup(remove);
                        ActivatePopup(PopupControl<Button>(trigger, e => e.Name == "ConfirmPrSavedViewRemoveButton"));
                        WaitFor(() => observer.ReadSetting(settingKey) == $"v1\n{siblingRecord}" &&
                            query.Text == "build" && passing.IsChecked == true && Rows().SequenceEqual([1]),
                            "only the chosen renamed row is removed and the current list filter is not reapplied");
                    }
                    else
                    {
                        WaitFor(() => Options().Select(AutomationProperties.GetName).SequenceEqual([sibling]),
                            "the fresh native menu reopens with only the unchanged surviving preset");
                        ActivatePopup(Options().Single());
                        WaitFor(() => query.Text == "Broken" && passing.IsChecked == false && Rows().SequenceEqual([2]),
                            "fresh view applies the original sibling filter to the same mounted PR data");
                    }

                    Button[] Options() => ((trigger.Flyout as Flyout)?.Content as Control)?.GetVisualDescendants()
                        .OfType<Button>().Where(e => e.IsEffectivelyVisible && e.Classes.Contains("pr-saved-view-option"))
                        .ToArray() ?? [];
                    Require(Volatile.Read(ref reads) == priorReads && vm.InspectorRecentPullRequests.SequenceEqual(loaded) &&
                        vm.SelectedPullRequest is null && vm.ActiveThread?.ThreadId == threadId &&
                        store.GetThread(threadId)!.Turns.Count == 0 && store.ReadComposerDraft(threadId) == "Unsent local draft." &&
                        store.ReadComposerQueue().Count == 0,
                        "local management affects only saved views, and applying only native filters, no fetching, reselection, dispatch, or draft change");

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

        static void ReplaceText(TextBox input, string value)
        {
            Require(input.IsFocused || input.Focus(), "actual popup rename text receives focus");
            var owner = TopLevel.GetTopLevel(input)!;
            var chord = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            owner.KeyPress(Key.A, chord, PhysicalKey.A, "a");
            owner.KeyRelease(Key.A, chord, PhysicalKey.A, "a");
            owner.KeyTextInput(value);
            Pump(65);
            Require(input.Text == value, "physical text input replaced the actual rename selection exactly");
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
