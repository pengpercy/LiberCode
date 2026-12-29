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
    // Frozen PullRequestDetailPanel.permissions.browser.test.tsx:212. Only
    // native scoped readonly observation is exercised; no merge/review action.
    internal static void NativePrSeenHeadReload()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "receipt.sqlite"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:pr-reload-fixture", checkout);
        var thread = store.CreateThread("pr-reload-fixture", "Fixture", "PR reload head", Selection);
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
        var reply = Reply(a, e);
        TaskCompletionSource<(int, string, string)>? held = null;
        var reads = 0;
        var fake = new GitHubSourceControlService(new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
        {
            Require(directory == checkout, "explicit seen-head reload remains bound to the fake checkout");
            if (exe == "git" && args[0] == "remote")
                return Task.FromResult((0, "origin https://github.com/owner/heads.git (fetch)", ""));
            if (exe == "git") return Task.FromResult((1, "", ""));
            Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                args.Zip(args.Skip(1)).Any(pair => pair is ("--repo", "github.com/owner/heads")),
                "explicit seen-head reload admits only existing inert read receipts, never PR or transport actions");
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
        TaskCompletionSource<(int, string, string)>? delayed = null, superseding = null;
        try
        {
            window.Show();
            Pump(120);
            Click(window, ButtonMatching(button => Equals(button.CommandParameter, "PR")));
            Await(() => vm.SelectedPullRequest?.Number == 11 &&
                vm.SelectedPullRequest.Model.HeadObject == a, "actual native PR detail opens with initial head");
            Pump(40);
            Require(Notice() is null && Baseline() == a, "first settled head is captured before reload");
            Refresh(b, e);
            Require(vm.SelectedPullRequest?.Model.HeadObject == b &&
                Notice()?.Contains(a[..7], StringComparison.Ordinal) == true && Baseline() == a,
                "actual selected native detail shows newer head and still pins the old baseline");
            Console.WriteLine("native PR seen-head reload preflight: actual owned PR11 detail shows advertised newer SHA and first shown baseline");
            Require(ReloadButton() is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "native explicit Load new commits action is missing from the actual warning");

            var old = vm.SelectedPullRequest;
            delayed = BeginReload();
            Require(ReferenceEquals(old, vm.SelectedPullRequest) && Baseline() == a &&
                Notice()?.Contains(a[..7], StringComparison.Ordinal) == true &&
                ReloadButton() is { IsEffectivelyEnabled: false },
                "held reload cannot acknowledge before its successful observation");
            var heldReadCount = ReadCount();
            var pendingButton = ReloadButton()!;
            pendingButton.Command!.Execute(pendingButton.CommandParameter);
            Pump(40);
            Require(ReadCount() == heldReadCount, "duplicate attempt while read held must not start another read");
            delayed.TrySetResult(Reply(b, e));
            Await(() => !Pending() && !ReferenceEquals(old, vm.SelectedPullRequest) &&
                vm.SelectedPullRequest?.Model.HeadObject == b && Baseline() == b,
                "accepted exact successful new observation advances baseline");
            Pump(40);
            Require(Notice() is null && ReloadButton()?.IsEffectivelyVisible == false,
                "successful exact acknowledgement retires the mounted warning and action");
            delayed = null;
            Console.WriteLine("native PR seen-head reload exact success: held old baseline, duplicate refused, new same-target receipt acknowledged");

            // A different pushed head arriving while the read was held does
            // not count as acknowledgement of the advertised target.
            Refresh(c, e);
            delayed = BeginReload();
            delayed.TrySetResult(Reply(d, e));
            Await(() => !Pending() && vm.SelectedPullRequest?.Model.HeadObject == d, "different newer receipt installed");
            Pump(40);
            Require(Baseline() == b && Notice()?.Contains(b[..7], StringComparison.Ordinal) == true,
                "different newer receipt cannot acknowledge the old advertised target");
            delayed = null;

            // A failed read removes the live detail, while retaining the
            // baseline for the same visit. The next valid observation may retry.
            delayed = BeginReload();
            delayed.TrySetResult((1, "", "fixture read failed"));
            Await(() => !Pending() && vm.SelectedPullRequest is null, "failed reload removes live detail");
            Require(Baseline() == b && Notice() is null, "failed reload cannot acknowledge");
            delayed = null;
            Refresh(d, e);
            Require(Baseline() == b && Notice()?.Contains(b[..7], StringComparison.Ordinal) == true,
                "fresh exact read restores the unacknowledged warning");
            delayed = BeginReload();
            delayed.TrySetResult(Reply("", e));
            Await(() => !Pending() && vm.SelectedPullRequest is { Number: 11 } row &&
                string.IsNullOrEmpty(row.Model.HeadObject), "missing observation installed");
            Require(Baseline() == b && Notice() is null, "missing head cannot acknowledge");
            delayed = null;
            Refresh(d, e);
            delayed = BeginReload();
            delayed.TrySetResult((0, $$"""
                [{"number":22,"title":"Other heads fixture","state":"OPEN","url":"https://github.com/owner/heads/pull/22",
                 "headRefName":"second","baseRefName":"main","headRefOid":"{{e}}"}]
                """, ""));
            Await(() => !Pending() && vm.SelectedPullRequest is null &&
                vm.InspectorRecentPullRequests.Count == 1, "missing PR cannot auto-visit a foreign target during acknowledgement");
            Require(Baseline() == b && Notice() is null, "missing PR cannot replace the first settled acknowledgement");
            delayed = null;
            Refresh(d, e);
            delayed = BeginReload();
            delayed.TrySetResult(Reply(d, e, duplicateFirst: true));
            Await(() => !Pending() && vm.InspectorRecentPullRequests.Count(row => row.Number == 11) == 2,
                "ambiguous observation installed");
            Require(Baseline() == b && Notice() is null, "ambiguous raw head cannot acknowledge");
            delayed = null;
            Refresh(d, e);
            Require(Baseline() == b && Notice()?.Contains(b[..7], StringComparison.Ordinal) == true,
                "missing and ambiguous reads preserve first settled acknowledgement");
            Console.WriteLine("native PR seen-head reload rejection: different head, failure, missing and duplicate receipts retain acknowledged baseline");

            // A newer ordinary refresh supersedes the held explicit read.
            delayed = BeginReload();
            Refresh(f, e);
            delayed.TrySetResult(Reply(d, e));
            Pump(160);
            Require(!Pending() && vm.SelectedPullRequest?.Model.HeadObject == f && Baseline() == b &&
                Notice()?.Contains(b[..7], StringComparison.Ordinal) == true,
                "superseded exact target cannot acknowledge or replace the latest observation");
            delayed = null;

            // A different explicit PR visit must retire the prior claim. Even
            // a same PR visit after returning must be independently captured.
            delayed = BeginReload();
            SelectCurrent(22);
            SelectCurrent(11);
            delayed.TrySetResult(Reply(f, e));
            Pump(160);
            Require(!Pending() && vm.SelectedPullRequest?.Number == 11 && Baseline() is null && Notice() is null,
                "foreign visit cannot consume the old held read after returning");
            delayed = null;
            Refresh(f, e);
            Require(Baseline() == f && Notice() is null, "fresh same PR observation captures its own new visit");
            Refresh(c, e);
            delayed = BeginReload();
            delayed.TrySetResult(Reply(c, e));
            Await(() => !Pending() && Baseline() == c && vm.SelectedPullRequest?.Model.HeadObject == c,
                "fresh visit can explicitly acknowledge its own target");
            Pump(40);
            Require(Notice() is null && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                vm.IsRightPanelOpen && vm.IsPullRequestTab,
                "only the current visible exact PR is acknowledged");
            delayed = null;

            // The pending-state notification itself can synchronously start a
            // newer refresh. The old physical click must not issue a stale
            // second request or acknowledge after that callback.
            Refresh(d, e);
            var beforeReentry = ReadCount();
            System.ComponentModel.PropertyChangedEventHandler reenter = (_, change) =>
            {
                if (change.PropertyName != "IsPrSeenHeadReloadPending" || !Pending()) return;
                lock (gate) reply = Reply(f, e);
                StartRefresh();
            };
            vm.PropertyChanged += reenter;
            try
            {
                Click(window, ReloadButton()!);
                Await(() => !Pending() && vm.SelectedPullRequest?.Model.HeadObject == f,
                    "synchronous pending observer installs the newer ordinary read");
                Pump(40);
                Require(ReadCount() == beforeReentry + 1 && Baseline() == c &&
                    Notice()?.Contains(c[..7], StringComparison.Ordinal) == true,
                    "reentrant refresh supersedes before explicit request admission");
            }
            finally { vm.PropertyChanged -= reenter; }

            // The old request is still current when it begins publication.
            // A real collection Reset observer requests a new held refresh
            // inside Clear(), before the old callback can add any row.
            var previousOnReset = vm.SelectedPullRequest;
            delayed = BeginReload();
            var readsBeforeReset = ReadCount();
            var resetSeen = false;
            System.Collections.Specialized.NotifyCollectionChangedEventHandler onReset = (_, change) =>
            {
                if (resetSeen || change.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset) return;
                resetSeen = true;
                superseding = new(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (gate) held = superseding;
                StartRefresh();
            };
            vm.InspectorRecentPullRequests.CollectionChanged += onReset;
            try
            {
                delayed.TrySetResult(Reply(f, e));
                Await(() => resetSeen && !Pending() && ReadCount() == readsBeforeReset + 1,
                    "synchronous list Reset starts a newer held request");
                Pump(80);
                Require(vm.InspectorRecentPullRequests.Count == 0 &&
                    ReferenceEquals(vm.SelectedPullRequest, previousOnReset) && Baseline() == c,
                    "retired callback cannot repopulate rows, status, or selected acknowledgement");
                superseding!.TrySetResult(Reply(d, e));
                Await(() => vm.SelectedPullRequest?.Model.HeadObject == d &&
                    vm.InspectorRecentPullRequests.Count == 2, "only newer read installs the fresh list");
                Pump(40);
                Require(Baseline() == c && Notice()?.Contains(c[..7], StringComparison.Ordinal) == true,
                    "newer read keeps the original baseline without acknowledging retired exact target");
                superseding = null;
            }
            finally { vm.InspectorRecentPullRequests.CollectionChanged -= onReset; }
            delayed = null;
            Console.WriteLine("native PR seen-head reload stale rejection: superseding refresh, peer-return visit and fresh acknowledgement isolated");
            Console.WriteLine("native PR seen-head reload accepted: physical read-only action and exact target success, failed or stale receipts cannot acknowledge");
        }
        finally
        {
            delayed?.TrySetResult(Reply(f, e));
            superseding?.TrySetResult(Reply(d, e));
            window.Close();
            type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        int ReadCount() { lock (gate) return reads; }
        string? Baseline() => (string?)type.GetField("_prFirstSeenHead", hidden)!.GetValue(vm);
        bool Pending() => type.GetField("_prSeenHeadReload", hidden)?.GetValue(vm) is not null;
        Button? ReloadButton() => panel.FindControl<Button>("LoadPrSeenHeadCommits");
        void StartRefresh() => type.GetMethod("RefreshLiveInspector", hidden)!.Invoke(vm, null);
        void Refresh(string head, string other)
        {
            var previous = vm.SelectedPullRequest;
            lock (gate) reply = Reply(head, other);
            StartRefresh();
            Await(() => vm.SelectedPullRequest?.Number == 11 &&
                !ReferenceEquals(previous, vm.SelectedPullRequest) &&
                (vm.SelectedPullRequest.Model.HeadObject ?? "") == head,
                "settled read installs the exact new native PR observation");
            Pump(40);
        }
        TaskCompletionSource<(int, string, string)> BeginReload()
        {
            var completion = new TaskCompletionSource<(int, string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            int before;
            lock (gate) { held = completion; before = reads; }
            Click(window, ReloadButton()!);
            Await(() => Pending() && ReadCount() == before + 1, "physical action starts exactly one existing scoped read");
            return completion;
        }
        void SelectCurrent(int number)
        {
            var row = vm.InspectorRecentPullRequests.Single(item => item.Number == number);
            Require(vm.SelectPullRequestCommand.CanExecute(row), "current row admits explicit selection");
            vm.SelectPullRequestCommand.Execute(row);
            Await(() => ReferenceEquals(vm.SelectedPullRequest, row), "exact selected detail changes");
            Pump(40);
        }
        Button ButtonMatching(Func<Button, bool> predicate) => panel.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && predicate(button));
        string? Notice() => panel.FindControl<Border>("PrSeenHeadNotice") is { IsEffectivelyVisible: true,
            Child: TextBlock { IsEffectivelyVisible: true } text } ? text.Text : null;
        static (int, string, string) Reply(string head, string other, bool duplicateFirst = false)
        {
            var first = $$"""
                {"number":11,"title":"First heads fixture","state":"OPEN","url":"https://github.com/owner/heads/pull/11",
                 "headRefName":"first","baseRefName":"main","headRefOid":"{{head}}"}
                """;
            var second = $$"""
                {"number":22,"title":"Other heads fixture","state":"OPEN","url":"https://github.com/owner/heads/pull/22",
                 "headRefName":"second","baseRefName":"main","headRefOid":"{{other}}"}
                """;
            var conflict = first.Replace("https://github.com/owner/heads/pull/11",
                "https://github.com/owner/other/pull/11", StringComparison.Ordinal);
            return (0, "[" + first + "," + second + (duplicateFirst ? "," + conflict : "") + "]", "");
        }
        static void Await(Func<bool> condition, string description)
        {
            for (var elapsed = 0; elapsed < 5000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), description);
        }
    }
}
