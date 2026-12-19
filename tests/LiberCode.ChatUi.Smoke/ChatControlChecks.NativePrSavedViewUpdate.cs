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
    internal static void NativePrSavedViewUpdate()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "pr-view-update-fixture";
        const string first = "Review queue", sibling = "My PRs";
        const string settingKey = "inspector.pullRequests.savedViews";
        string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        var firstRecord = $"{Encode(first)}\t{Encode("build")}\t1";
        var updatedRecord = $"{Encode(first)}\t{Encode("Broken")}\t0";
        var peerRecord = $"{Encode(first)}\t{Encode("Green")}\t1";
        var siblingRecord = $"{Encode(sibling)}\t{Encode("running")}\t0";
        var initialRecords = $"v1\n{firstRecord}\n{siblingRecord}";
        var updatedRecords = $"v1\n{updatedRecord}\n{siblingRecord}";
        var peerRecords = $"v1\n{peerRecord}\n{siblingRecord}";
        const string data = """
            [
              {"number":1,"state":"OPEN","title":"Green build","statusCheckRollup":[{"status":"COMPLETED","conclusion":"SUCCESS"}]},
              {"number":2,"state":"OPEN","title":"Broken build","statusCheckRollup":[{"status":"COMPLETED","conclusion":"FAILURE"}]},
              {"number":3,"state":"OPEN","title":"Build running","statusCheckRollup":[{"status":"IN_PROGRESS"}]},
              {"number":4,"state":"OPEN","title":"No checks yet"}
            ]
            """;
        var root = Directory.CreateTempSubdirectory("lc-pr-saved-view-update-");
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
            RunMount(mutate: true);
            RunMount(mutate: false);
            Console.WriteLine("Native saved PR update accepted: only the selected live filter pair changed, stale peer edit refused, sibling preserved across remount.");

            void RunMount(bool mutate)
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
                    using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                    if (mutate)
                    {
                        ApplyPreset(first);
                        WaitFor(() => query.Text == "build" && passing.IsChecked == true && Rows().SequenceEqual([1]),
                            "the first stored view is already available and applies its original exact filter");

                        SetFilters("Broken", false, 2);
                        OpenManagement();
                        Require(observer.ReadSetting(settingKey) == initialRecords,
                            "rendering and changing the live list did not yet alter either saved record");
                        Console.WriteLine("Native saved PR update preflight: existing two-view popup mounted; original record and distinct live query/check pair proven.");
                        var update = FindUpdate(first);
                        Require(update is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                            "W1210 rebuilt red: the existing saved-view manager must offer updating one selected record to the current query and checks");
                        ActivatePopup(update!);
                        WaitFor(() => observer.ReadSetting(settingKey) == updatedRecords &&
                            query.Text == "Broken" && passing.IsChecked == false && Rows().SequenceEqual([2]),
                            "physical Update stores only the first record's new pair, preserving its name and exact sibling bytes");
                        ClosePopup();

                        SetFilters("No checks", true, 4);
                        ApplyPreset(first);
                        WaitFor(() => query.Text == "Broken" && passing.IsChecked == false && Rows().SequenceEqual([2]),
                            "the updated filter pair is actually applied from the existing persistent popup, not merely written");

                        SetFilters("No checks", true, 4);
                        OpenManagement();
                        var stale = FindUpdate(first);
                        Require(stale is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                            "the reopened management popup has a real action on the exact prior record");
                        Require(observer.TryTransformSetting(settingKey, raw => raw == updatedRecords ? peerRecords : null,
                                timeoutSeconds: 1) && observer.ReadSetting(settingKey) == peerRecords,
                            "independent SQLite peer replaced only the selected pair after this popup captured it");
                        ActivatePopup(stale!);
                        var failure = PopupControl<TextBlock>(trigger, c => c.Name == "PrSavedViewFeedback");
                        Require(!string.IsNullOrWhiteSpace(failure.Text) && observer.ReadSetting(settingKey) == peerRecords &&
                            query.Text == "No checks" && passing.IsChecked == true && Rows().SequenceEqual([4]),
                            "stale Update refuses to overwrite either record, keeps the active query unchanged and shows feedback");
                        ClosePopup();
                    }
                    else
                    {
                        Require(observer.ReadSetting(settingKey) == peerRecords,
                            "the new window reads the surviving peer update and untouched sibling from the same database");
                        ApplyPreset(first);
                        WaitFor(() => query.Text == "Green" && passing.IsChecked == true && Rows().SequenceEqual([1]),
                            "the remounted popup restores the peer record instead of stale local data");
                        ApplyPreset(sibling);
                        WaitFor(() => query.Text == "running" && passing.IsChecked == false && Rows().SequenceEqual([3]),
                            "the independent sibling still restores its original pair and exact row");
                    }

                    void OpenManagement()
                    {
                        Click(window, trigger);
                        _ = PopupControl<Button>(trigger, b => b.Classes.Contains("pr-saved-view-option") &&
                            AutomationProperties.GetName(b) == first);
                        _ = PopupControl<Button>(trigger, b => b.Classes.Contains("pr-saved-view-option") &&
                            AutomationProperties.GetName(b) == sibling);
                        ActivatePopup(PopupControl<Button>(trigger, b => b.Name == "ManagePrSavedViewsButton"));
                        _ = PopupControl<Button>(trigger, b => b.Classes.Contains("pr-saved-view-rename") &&
                            AutomationProperties.GetName(b)?.Contains(first, StringComparison.Ordinal) == true);
                    }

                    void ApplyPreset(string name)
                    {
                        Click(window, trigger);
                        ActivatePopup(PopupControl<Button>(trigger, b => b.Classes.Contains("pr-saved-view-option") &&
                            AutomationProperties.GetName(b) == name));
                        WaitFor(() => trigger.Flyout is Flyout { IsOpen: false },
                            "applying the existing preset closes its actual popup");
                    }

                    Button? FindUpdate(string name) => ((trigger.Flyout as Flyout)?.Content as Control)
                        ?.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                            b.IsEffectivelyVisible && b.Classes.Contains("pr-saved-view-update") &&
                            AutomationProperties.GetName(b)?.Contains(name, StringComparison.Ordinal) == true);

                    void SetFilters(string text, bool check, int row)
                    {
                        ReplaceText(query, text);
                        if (passing.IsChecked != check) Click(window, passing);
                        WaitFor(() => query.Text == text && passing.IsChecked == check && Rows().SequenceEqual([row]),
                            "physical query and check controls project exactly the selected live PR row");
                    }

                    void ClosePopup()
                    {
                        if (trigger.Flyout is Flyout popup) popup.Hide();
                        WaitFor(() => trigger.Flyout is Flyout { IsOpen: false },
                            "explicit fixture popup close leaves the owned list mounted");
                    }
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
            Require(input.IsFocused || input.Focus(), "the mounted PR query receives native focus");
            var owner = TopLevel.GetTopLevel(input)!;
            var chord = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            owner.KeyPress(Key.A, chord, PhysicalKey.A, "a");
            owner.KeyRelease(Key.A, chord, PhysicalKey.A, "a");
            owner.KeyTextInput(value);
            Pump(65);
            Require(input.Text == value, "physical text input replaced the actual query selection exactly");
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
