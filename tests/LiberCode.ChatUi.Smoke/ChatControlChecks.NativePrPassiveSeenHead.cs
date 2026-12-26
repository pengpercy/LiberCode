using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen pullRequestDetail.logic.test.ts:1078. Actual native selected
    // detail + passive banner, no real git/gh commands, actions or networking.
    internal static void NativePrPassiveSeenHead()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "receipt.sqlite"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:pr-seen-fixture", checkout);
        var thread = store.CreateThread("pr-seen-fixture", "Fixture", "PR seen head", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var type = typeof(MainWindowViewModel);
        var a = new string('a', 40);
        var b = new string('b', 40);
        var c = new string('c', 40);
        var d = new string('d', 40);
        var e = new string('e', 40);
        var f = new string('f', 40);
        var gate = new object();
        var reply = Reply("", e);
        TaskCompletionSource<(int, string, string)>? held = null;
        var reads = 0;
        var fake = new GitHubSourceControlService(new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
        {
            Require(directory == checkout, "seen-head reads remain bound to the fake checkout");
            if (exe == "git" && args[0] == "remote")
                return Task.FromResult((0, "origin https://github.com/owner/heads.git (fetch)", ""));
            if (exe == "git") return Task.FromResult((1, "", ""));
            Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                args.Zip(args.Skip(1)).Any(pair => pair is ("--repo", "github.com/owner/heads")),
                "seen-head admits only inert read receipts, never PR or transport actions");
            lock (gate)
            {
                reads++;
                if (held is { } wait)
                {
                    held = null;
                    return wait.Task;
                }
                return Task.FromResult(reply);
            }
        }));
        type.GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 800, Height = 850, Content = panel };
        TaskCompletionSource<(int, string, string)>? delayed = null;
        try
        {
            window.Show();
            Pump(120);
            Click(window, ButtonMatching(button => Equals(button.CommandParameter, "PR")));
            Await(() => vm.SelectedPullRequest?.Number == 11, "actual native PR detail opens");
            Require(string.IsNullOrEmpty(vm.SelectedPullRequest!.Model.HeadObject) && Notice() is null,
                "missing first head cannot create a seen warning");
            Refresh(f, e, missingFirstState: true);
            Require(Notice() is null, "default OPEN label with no actually observed state cannot capture a head");
            Refresh(f, e, conflictingFirst: true);
            Require(vm.InspectorRecentPullRequests.Count(row => row.Number == 11) == 2 && Notice() is null,
                "same-number malformed URL sibling is actually visible but cannot capture a first head");
            Refresh(a, e);
            Require(Notice() is null, "first settled valid OPEN head is only captured, not reported as new");
            Refresh(a.ToUpperInvariant(), e);
            Require(Notice() is null, "same head after refresh has no warning");
            Refresh(b, e);
            Require(vm.IsRightPanelOpen && vm.IsPullRequestTab && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                vm.SelectedPullRequest?.Number == 11 && vm.SelectedPullRequest.Model.HeadObject == b &&
                panel.FindControl<ScrollViewer>("InspectorPullRequestScroll") is { IsEffectivelyVisible: true },
                "actual selected PR 11 detail and exact refreshed head are visible before checking the passive warning");
            Console.WriteLine("native PR passive seen head preflight: actual owned PR11 detail mounted, missing/ambiguous reads refused, first settled and case-equal refresh observed, exact newer head b installed");
            Require(Notice()?.Contains(a[..7], StringComparison.Ordinal) == true,
                "native PR seen head warning retains first settled SHA when refresh changes it");
            Refresh(c, e, missingFirstState: true);
            Require(Notice() is null, "missing observed OPEN state cannot show a warning");
            Refresh(c, e, conflictingFirst: true);
            Require(vm.InspectorRecentPullRequests.Count(row => row.Number == 11) == 2 && Notice() is null,
                "conflicting same-number raw sibling suppresses warning without replacing the first head");
            Refresh("", e);
            Require(Notice() is null, "missing observation cannot produce a warning or seize first head");
            Refresh("not-a-commit", e);
            Require(Notice() is null, "invalid head cannot produce a warning");
            Refresh(c, e);
            Require(Notice()?.Contains(a[..7], StringComparison.Ordinal) == true,
                "missing or invalid observation cannot reset the first settled SHA");
            lock (gate) reply = (1, "", "fixture read failed");
            StartRefresh();
            Await(() => vm.SelectedPullRequest is null, "failed read removes live detail");
            Require(Notice() is null, "failed read cannot keep a live warning visible");
            Refresh(c, e);
            Require(Notice()?.Contains(a[..7], StringComparison.Ordinal) == true,
                "a failed read does not reset the same visit's first valid head");

            // A slow older refresh cannot consume the latest visit or move the
            // first SHA when a newer exact read has already become visible.
            delayed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int before;
            lock (gate) { held = delayed; before = reads; }
            var version = (int)type.GetField("_workspaceRequest", hidden)!.GetValue(vm)!;
            var oldOperation = (Task)type.GetMethod("LoadRichGitHubInspectorAsync", hidden)!
                .Invoke(vm, [checkout, "PR", version])!;
            Await(() => { lock (gate) return reads > before; }, "older read is held at the fake receipt");
            Refresh(d, e);
            delayed.TrySetResult(Reply(f, e));
            Await(() => oldOperation.IsCompleted, "older read actually finished after the newer read");
            oldOperation.GetAwaiter().GetResult();
            Pump(60);
            Require(vm.SelectedPullRequest?.Model.HeadObject == d &&
                Notice()?.Contains(a[..7], StringComparison.Ordinal) == true,
                "stale asynchronous refresh cannot update the current seen-head observation");
            delayed = null;

            // Explicit selection commands can arrive from the current list
            // while a detail is mounted. A different PR whose observation is
            // invalid or duplicated still ends the preceding visit; going
            // straight back via the current first row must capture anew.
            Refresh(d, e, invalidOther: true);
            Require(Notice()?.Contains(a[..7], StringComparison.Ordinal) == true,
                "same valid first PR still has its original baseline");
            SelectCurrent(22);
            Require(Notice() is null, "distinct PR with invalid route cannot produce a warning");
            SelectCurrent(11);
            Require(Notice() is null, "return after invalid observation starts a fresh visit");
            Refresh(c, e, duplicateOther: true);
            Require(Notice()?.Contains(d[..7], StringComparison.Ordinal) == true,
                "first settled head after invalid visit is independent");
            SelectCurrent(22);
            Require(Notice() is null, "duplicate raw PR observation cannot seize a latch even if list deduplicates");
            SelectCurrent(11);
            Require(Notice() is null, "return after ambiguous observation starts a fresh visit");
            Refresh(d, e);
            Require(Notice()?.Contains(c[..7], StringComparison.Ordinal) == true,
                "first settled head after ambiguous visit is independent");

            Click(window, ButtonMatching(button => ReferenceEquals(button.Command, vm.BackToPullRequestListCommand)));
            Await(() => vm.SelectedPullRequest is null, "actual back retires the visited detail");
            Open(22);
            Require(Notice() is null, "another visited PR captures its own first head");
            Refresh(d, f, expectedNumber: 22);
            Require(Notice()?.Contains(e[..7], StringComparison.Ordinal) == true &&
                Notice()?.Contains(a[..7], StringComparison.Ordinal) == false,
                "other PR keeps its own first head with no inherited prior visit");
            Click(window, ButtonMatching(button => ReferenceEquals(button.Command, vm.BackToPullRequestListCommand)));
            Open(11);
            Require(Notice() is null, "returning to the earlier PR begins a new visit");
            Refresh(c, f);
            Require(Notice()?.Contains(d[..7], StringComparison.Ordinal) == true,
                "new visit pins the first settled head shown in that visit");
            vm.IsRightPanelOpen = false;
            Pump(40);
            Require(Notice() is null, "closing the right panel retires passive warning");
            Console.WriteLine("native PR passive seen head accepted: settled head latch, refreshed warning, missing and stale receipts, isolated visit");
        }
        finally
        {
            delayed?.TrySetResult(Reply(f, e));
            window.Close();
            type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        void StartRefresh() => type.GetMethod("RefreshLiveInspector", hidden)!.Invoke(vm, null);
        void Refresh(string head, string other, int expectedNumber = 11, bool invalidOther = false,
            bool duplicateOther = false, bool missingFirstState = false, bool conflictingFirst = false)
        {
            var previous = vm.SelectedPullRequest;
            lock (gate) reply = Reply(head, other, invalidOther, duplicateOther, missingFirstState, conflictingFirst);
            StartRefresh();
            Await(() => vm.SelectedPullRequest?.Number == expectedNumber &&
                !ReferenceEquals(previous, vm.SelectedPullRequest) &&
                (vm.SelectedPullRequest.Model.HeadObject ?? "") == (expectedNumber == 11 ? head : other),
                "settled read installs the exact new native PR observation");
            Pump(40);
        }
        void Open(int number)
        {
            Click(window, ButtonMatching(button => ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                button.CommandParameter is PullRequestItemViewModel row && row.Number == number));
            Await(() => vm.SelectedPullRequest?.Number == number, "actual PR row opens detail");
            Pump(40);
        }
        void SelectCurrent(int number)
        {
            var row = vm.InspectorRecentPullRequests.Single(item => item.Number == number);
            Require(vm.SelectPullRequestCommand.CanExecute(row), "current real list row command admits explicit selection");
            vm.SelectPullRequestCommand.Execute(row);
            Await(() => ReferenceEquals(vm.SelectedPullRequest, row), "real selected detail is the exact explicit row");
            Pump(40);
        }
        Button ButtonMatching(Func<Button, bool> predicate) => panel.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && predicate(button));
        string? Notice() => panel.FindControl<Border>("PrSeenHeadNotice") is { IsEffectivelyVisible: true,
            Child: TextBlock { IsEffectivelyVisible: true } text } ? text.Text : null;
        static (int, string, string) Reply(string head, string other, bool invalidOther = false,
            bool duplicateOther = false, bool missingFirstState = false, bool conflictingFirst = false)
        {
            var first = $$"""
                {"number":11,"title":"First heads fixture","state":"OPEN","url":"https://github.com/owner/heads/pull/11",
                 "headRefName":"first","baseRefName":"main","headRefOid":"{{head}}"}
                """;
            var otherUrl = invalidOther ? "https://github.com/owner/other/pull/22" : "https://github.com/owner/heads/pull/22";
            var second = $$"""
                {"number":22,"title":"Other heads fixture","state":"OPEN","url":"{{otherUrl}}",
                 "headRefName":"second","baseRefName":"main","headRefOid":"{{other}}"}
                """;
            if (missingFirstState)
                first = first.Replace("\"state\":\"OPEN\",", "", StringComparison.Ordinal);
            var conflict = first.Replace("https://github.com/owner/heads/pull/11",
                "https://github.com/owner/other/pull/11", StringComparison.Ordinal);
            return (0, "[" + first + "," + second + (duplicateOther ? "," + second : "") +
                (conflictingFirst ? "," + conflict : "") + "]", "");
        }
        static void Await(Func<bool> condition, string description)
        {
            for (var elapsed = 0; elapsed < 5000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), description);
        }
    }
}
