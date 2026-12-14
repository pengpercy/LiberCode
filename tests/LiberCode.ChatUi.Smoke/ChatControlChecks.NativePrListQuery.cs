using System.Collections.Concurrent;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePrListQuery()
    {
        // pullRequestList.logic.test.ts:170-175. Only octocat has an author;
        // seed the real avatar cache before any row can reach HTTP or curl.
        const string snapshot = """
            [
              {"number":42,"title":"Fix bitbucket pull request commit links","state":"OPEN",
               "url":"https://github.com/pingdotgg/t3code/pull/42","author":{"login":"octocat"},
               "headRefName":"feat/branch-42","baseRefName":"main","body":"missing","additions":1},
              {"number":43,"title":"Fix bitbucket links","state":"OPEN",
               "url":"https://github.com/pingdotgg/t3code/pull/43","statusCheckRollup":[{"state":"FAILURE"}]},
              {"number":44,"title":"Other commit","state":"OPEN","url":"https://github.com/pingdotgg/t3code/pull/44"}
            ]
            """;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var avatars = (ConcurrentDictionary<string, Bitmap>)typeof(PullRequestItemViewModel)
            .GetField("AvatarCache", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        using var avatar = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        var root = Directory.CreateTempSubdirectory("libercode-pr-query-");
        Require(avatars.TryAdd("octocat", avatar), "the test owns a fresh offline avatar cache entry");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            var one = root.CreateSubdirectory("one").FullName;
            var two = root.CreateSubdirectory("two").FullName;
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:one", one);
            store.WriteSetting("project.location:two", two);
            var first = store.CreateThread("one", "One", "First", Selection);
            var second = store.CreateThread("two", "Two", "Second", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = first };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var requests = 0;
            var machine = new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                Require(directory == one || directory == two, "only the two isolated fixtures can be read");
                if (exe == "git" && args[0] == "remote")
                    return Task.FromResult((0, "origin https://github.com/pingdotgg/t3code.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]), "only an inert list read is allowed");
                Interlocked.Increment(ref requests);
                return Task.FromResult((0, directory == one ? snapshot : "[]", ""));
            });
            var type = typeof(MainWindowViewModel);
            type.GetField("_inspectorGitHub", hidden)!.SetValue(vm, new GitHubSourceControlService(machine));
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 720, Height = 740, Content = panel };
            try
            {
                window.Show();
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => vm.SelectedPullRequest is { Number: 42 } row && ReferenceEquals(row.AuthorAvatar, avatar),
                    "the inert list mounted with its cached avatar");
                Back();
                var loaded = vm.InspectorRecentPullRequests.ToArray();
                Require(loaded.Select(row => row.Number).SequenceEqual([42, 43, 44]) && Rows().SequenceEqual(loaded),
                    "all three source rows are visible in the original rank order");
                Console.WriteLine("PR initial: cached octocat; ranked 42,43,44");
                var query = panel.FindControl<TextBox>("PrListQuery");
                Require(query is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && OwnsPoint(query),
                    "the loaded native PR list must offer a usable local text filter");
                var input = query!;
                var checks = panel.FindControl<CheckBox>("PassingPrChecksFilter")!;
                var empty = panel.FindControl<TextBlock>("PrListNoMatches")!;
                var startReads = Volatile.Read(ref requests);
                Search("bitbucket comm", loaded[0]);
                Search("commit   octo", loaded[0]);
                Press(Buttons().Single());
                Require(ReferenceEquals(vm.SelectedPullRequest, loaded[0]) && vm.IsPullRequestDetailVisible,
                    "the filtered button opens the original detail");
                Back();
                Require(input.Text == "commit   octo" && Rows().SequenceEqual([loaded[0]]),
                    "Back retains the exact query and visible identity");
                Search("bitbucket missing");
                Search("main");
                Search("github");
                Search(" #42  T3CODE  BRANCH-42 ", loaded[0]);
                Search("bitbucket", loaded[0], loaded[1]);
                Press(checks);
                Require(checks.IsChecked == true && Rows().SequenceEqual([loaded[0]]),
                    "passing or unknown intersects the query and excludes failures");
                Press(checks);
                Require(checks.IsChecked == false && Rows().SequenceEqual([loaded[0], loaded[1]]) &&
                    vm.InspectorRecentPullRequests.SequenceEqual(loaded) && Volatile.Read(ref requests) == startReads,
                    "typing, selecting, returning and filtering neither refresh nor replace the source list");

                // The normal refresh must not force open an unrelated initial detail over an active search.
                Search("bitbucket missing");
                var request = (int)type.GetField("_workspaceRequest", hidden)!.GetValue(vm)!;
                var refresh = (Task)type.GetMethod("LoadRichGitHubInspectorAsync", hidden)!.Invoke(vm, [one, "PR", request])!;
                WaitFor(() => refresh.IsCompleted && vm.InspectorRecentPullRequests.Count == 3 &&
                    !ReferenceEquals(loaded[0], vm.InspectorRecentPullRequests[0]), "the same checkout published a fresh list");
                refresh.GetAwaiter().GetResult();
                Require(vm.SelectedPullRequest is null && input.Text == "bitbucket missing" && Rows().Length == 0 &&
                    empty.IsEffectivelyVisible, "refresh preserves the no-match list instead of opening the first detail");
                var fresh = vm.InspectorRecentPullRequests.ToArray();
                var replacement = new PullRequestItemViewModel(fresh[2].Model with { Title = "Missing BITBUCKET links" });
                vm.InspectorRecentPullRequests[2] = replacement;
                WaitFor(() => Rows().SequenceEqual([replacement]) && !empty.IsEffectivelyVisible,
                    "a replaced row updates a query-only projection");
                Search("   ", fresh[0], fresh[1], replacement);
                Search("bitbucket", fresh[0], fresh[1], replacement);
                Press(checks);
                Require(checks.IsChecked == true && Rows().SequenceEqual([fresh[0], replacement]),
                    "the current query and checks are both active before switching projects");
                vm.ActiveThread = second;
                WaitFor(() => vm.ActiveThread?.ThreadId == second.ThreadId && string.IsNullOrEmpty(input.Text) &&
                    checks.IsChecked == false && vm.InspectorRecentPullRequests.Count == 0 && Rows().Length == 0 &&
                    !empty.IsEffectivelyVisible, "the new project drops stale queries, filters and matches");
                vm.SelectPullRequestCommand.Execute(replacement);
                Require(vm.SelectedPullRequest is null && store.GetThread(first.ThreadId)!.Turns.Count == 0 &&
                    store.GetThread(second.ThreadId)!.Turns.Count == 0, "no stale row, send or thread mutation");
                Console.WriteLine("PR local query: cached avatar, original rows, detail/back, checks, refresh and project scope");

                Button[] Buttons() => panel.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.SelectPullRequestCommand) && b.CommandParameter is PullRequestItemViewModel).ToArray();
                PullRequestItemViewModel[] Rows() => Buttons().Select(b => (PullRequestItemViewModel)b.CommandParameter!).ToArray();
                bool OwnsPoint(Control c) => c.Bounds.Width > 0 && window.InputHitTest(Center(c, window)) is Visual hit &&
                    (ReferenceEquals(hit, c) || c.IsVisualAncestorOf(hit));
                void Press(Button button)
                {
                    WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && OwnsPoint(button),
                        "the PR control owns its center hit");
                    Click(window, button);
                }
                void Back()
                {
                    Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.BackToPullRequestListCommand)));
                    Require(vm.IsPullRequestListVisible, "Back shows the native PR list");
                }
                void Search(string text, params PullRequestItemViewModel[] expected)
                {
                    Require(input.Focus(), "the native query takes focus");
                    input.SelectAll();
                    window.KeyTextInput(text);
                    Pump(70);
                    Require(input.Text == text && Rows().SequenceEqual(expected) && vm.SelectedPullRequest is null &&
                        empty.IsEffectivelyVisible == (expected.Length == 0), "visible PR matches for " + text);
                    Console.WriteLine($"PR query [{text}]: {string.Join(",", Rows().Select(row => row.Number))}");
                }
            }
            finally
            {
                window.Close();
                type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally
        {
            avatars.TryRemove("octocat", out _);
            root.Delete(recursive: true);
        }
    }
}
