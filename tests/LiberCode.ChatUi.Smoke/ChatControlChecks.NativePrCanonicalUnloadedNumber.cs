using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePrCanonicalUnloadedNumber()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string url = "https://github.com/acme/web/pull/42";
        var temp = Directory.CreateTempSubdirectory("libercode-pr-lookup-unloaded-");
        var ghRepo = Environment.GetEnvironmentVariable("GH_REPO");
        var ghHost = Environment.GetEnvironmentVariable("GH_HOST");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Environment.SetEnvironmentVariable("GH_HOST", null);
            var acme = temp.CreateSubdirectory("acme-web").FullName;
            var noRoute = temp.CreateSubdirectory("no-github-repository").FullName;
            var database = Path.Combine(temp.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:owned-pr", acme);
            store.WriteSetting("project.location:no-pr", noRoute);
            var owner = store.CreateThread("owned-pr", "Fixture", "Own repository", Selection);
            var other = store.CreateThread("no-pr", "Fixture", "No repository", Selection);
            store.WriteComposerDraft(owner.ThreadId, "Keep own draft.");
            store.WriteComposerDraft(other.ThreadId, "Keep other draft.");
            var vm = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var remoteReads = 0;
            var noRouteReads = 0;
            var lists = 0;
            var machine = new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                Require(directory == acme || directory == noRoute, "only dedicated offline fixture checkouts may be queried");
                if (exe == "git" && args.SequenceEqual(["remote", "-v"]))
                {
                    if (directory == noRoute)
                    {
                        Interlocked.Increment(ref noRouteReads);
                        return Task.FromResult((0, "", ""));
                    }
                    Interlocked.Increment(ref remoteReads);
                    return Task.FromResult((0, "origin https://github.com/acme/web.git (fetch)", ""));
                }
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(directory == acme && exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.TakeLast(2).SequenceEqual(["--repo", "github.com/acme/web"]),
                    "only an offline PR list read of the exact authenticated repository is allowed");
                Interlocked.Increment(ref lists);
                return Task.FromResult((0, "[]", ""));
            });
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, new GitHubSourceControlService(machine));
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 820, Height = 760, Content = panel };
            var launches = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launches.Add);
            try
            {
                window.Show();
                window.Activate();
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => Volatile.Read(ref remoteReads) > 0 && Volatile.Read(ref lists) > 0 &&
                    vm.IsRightPanelOpen && vm.IsPullRequestTab && vm.IsPullRequestListVisible &&
                    vm.InspectorGitHubStatus.Length > 0 && vm.InspectorGitHubStatus != "正在读取 GitHub…" &&
                    vm.InspectorRecentPullRequests.Count == 0,
                    "real native PR panel completes a verified acme/web list observation without #42");
                var priorStatus = vm.InspectorGitHubStatus;
                var baselineListReads = Volatile.Read(ref lists);
                var field = panel.FindControl<TextBox>("PrListQuery")!;
                SelectableTextBlock? Preview() => panel.FindControl<SelectableTextBlock>("PrNumberLookupPreview");
                TypeQuery("#42");
                Console.WriteLine("W1110 canonical preflight: verified repository observed with empty PR list and physical #42 input.");
                var action = panel.FindControl<Button>("LinkLoadedPrNumberButton");
                Require(action is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "W1110 canonical red: #42 must resolve for a verified repository without a loaded row.");
                var button = action!;
                WaitFor(() => button.IsEffectivelyEnabled && button.IsEffectivelyVisible,
                    "owned repository can resolve a number independent of an absent list row");
                Require(typeof(MainWindowViewModel).GetProperty("PrNumberLookupPreview")?.GetValue(vm) is "", "typing #42 does not calculate a visible preview");
                Require(Preview() is not { IsEffectivelyVisible: true }, "the empty preview is visually hidden before explicit lookup");
                Require(launches.Count == 0, "typing #42 does not navigate");
                Require(observer.FindLocalPullRequestThreadIds(url, "owned-pr").Count == 0,
                    "typing #42 does not persist a relationship");
                Press(button);
                WaitFor(() => Preview() is { IsEffectivelyVisible: true, Text: url } && vm.SelectedPullRequest is null,
                    "the explicit action presents only the inert exact canonical own-repository URL");
                Require(Volatile.Read(ref lists) == baselineListReads && launches.Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(url, "owned-pr").Count == 0 &&
                    vm.InspectorRecentPullRequests.Count == 0, "not-loaded resolution did not fetch or fabricate a PR or durable link");

                vm.SelectThreadCommand.Execute(other);
                WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId && Preview() is not { IsEffectivelyVisible: true },
                    "visiting another conversation synchronously retires the former repository's preview");
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => Volatile.Read(ref noRouteReads) > 0 && vm.IsPullRequestListVisible &&
                    field.IsEffectivelyVisible && vm.InspectorGitHubStatus.Length > 0 &&
                    vm.InspectorGitHubStatus != "正在读取 GitHub…" && vm.InspectorGitHubStatus != priorStatus,
                    "the actual second checkout's no-repository result published to the current inspector");
                TypeQuery("#42");
                if (button.IsEffectivelyEnabled && button.IsEffectivelyVisible) Press(button);
                Require(Preview() is not { IsEffectivelyVisible: true } && vm.SelectedPullRequest is null &&
                    !button.IsEffectivelyEnabled && Volatile.Read(ref lists) == baselineListReads && launches.Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(url, "owned-pr").Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(url, "no-pr").Count == 0 &&
                    observer.ReadComposerDraft(owner.ThreadId) == "Keep own draft." &&
                    observer.ReadComposerDraft(other.ThreadId) == "Keep other draft." &&
                    observer.GetThread(owner.ThreadId)!.Turns.Count == 0 && observer.GetThread(other.ThreadId)!.Turns.Count == 0 &&
                    observer.ReadComposerQueue().Count == 0,
                    "a different no-repository owner cannot reuse the URL; local drafts, links, turns and navigation stay untouched");
                Console.WriteLine("W1110 native canonical PR number: an unloaded #42 resolves inertly for the verified repository and clears on a no-repository visit.");
                void TypeQuery(string text)
                {
                    if (!field.IsFocused) Press(field);
                    var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(Key.A, primary, PhysicalKey.A, "a");
                    window.KeyRelease(Key.A, primary, PhysicalKey.A, "a");
                    window.KeyTextInput(text);
                    WaitFor(() => field.IsFocused && field.Text == text && vm.PullRequestQuery == text,
                        "physical text reaches the actual bound PR search");
                }
                void Press(Control target)
                {
                    target.BringIntoView();
                    Point at = default;
                    WaitFor(() => target.IsEffectivelyVisible && target.IsEffectivelyEnabled && target.IsArrangeValid &&
                        target.Bounds.Width > 0 && target.Bounds.Height > 0 &&
                        window.InputHitTest(at = Center(target, window)) is Visual hit &&
                        (target == hit || target.IsVisualAncestorOf(hit)),
                        "the mounted PR lookup control owns the physical pointer target");
                    window.MouseMove(at);
                    window.MouseDown(at, MouseButton.Left);
                    window.MouseUp(at, MouseButton.Left);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_REPO", ghRepo);
            Environment.SetEnvironmentVariable("GH_HOST", ghHost);
            temp.Delete(recursive: true);
        }
    }
}
