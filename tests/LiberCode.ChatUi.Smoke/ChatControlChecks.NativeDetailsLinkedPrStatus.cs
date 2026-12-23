using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ThreadStatusIndicators.test.ts:59. Only display an already-owned
    // local association and synthetic cached PR receipt. No provider/Git fetch.
    internal static void NativeDetailsLinkedPrStatus()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "details-linked-pr-fixture";
        const string repository = "github.com/example/repo";
        const string url = "https://github.com/example/repo/pull/42";
        const string exact = "PR #42 - Merged: Feature PR";
        const string json = """
            [{"number":42,"title":"Feature PR","state":"MERGED","isDraft":false,
              "url":"https://github.com/example/repo/pull/42","headRefName":"feature/current","baseRefName":"main"}]
            """;
        var fixture = Directory.CreateTempSubdirectory("lc-details-linked-pr-");
        var localization = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", true)!;
        var languageProperty = localization.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var changeLanguage = localization.GetMethod("SetLanguage", BindingFlags.Public | BindingFlags.Static)!;
        var priorLanguage = languageProperty.GetValue(null);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
        Window? window = null, palette = null;
        MainWindowViewModel? vm = null;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            store.WriteSetting("project.location:" + project, root);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Linked other branch conversation", Selection);
            var neighbor = store.CreateThread(project, "Fixture", "Unlinked neighbor", Selection);
            store.WriteComposerDraft(thread.ThreadId, "Leave the existing draft untouched.");
            Require(store.SetLocalPullRequestLink(project, thread.ThreadId, url, true) &&
                store.FindLocalPullRequestThreadIds(url, project).SetEquals([thread.ThreadId]),
                "only the exact own synthetic conversation has an explicit durable canonical PR42 link");
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "inert linked PR fixture disables app updates before creating its workspace");
            changeLanguage.Invoke(null, ["English"]);
            vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetField("_activeRightPanelTab", hidden)!.SetValue(vm, "PR");
            typeof(MainWindowViewModel).GetField("_isRightPanelOpen", hidden)!.SetValue(vm, true);
            var details = new ThreadDetails();
            window = new Window { Width = 440, Height = 860, Content = details };
            window.Show();
            window.Activate();
            Pump(80);
            details.DataContext = vm;
            vm.IsDetailsGitAvailable = true;
            vm.DetailsBranchName = "feature/other";
            vm.CurrentDetailsBranchPullRequest = null;

            var parse = typeof(GitHubSourceControlService).GetMethod("ParsePullRequestDetailsJson",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            var bind = typeof(MainWindowViewModel).GetMethod("BindPalettePullRequestSnapshot", hidden)!;
            var snapshot = ((IReadOnlyList<PullRequestDetail>)parse.Invoke(null, [json, "example/repo"])!).Single();
            AddSnapshot();

            // Positive existing behavior: the physical mounted palette displays
            // the same durable link's exact merged receipt before the new Details assertion.
            var paletteType = typeof(MainWindow).Assembly.GetType("LiberCode.Views.WorkspaceCommandPalette", true)!;
            palette = (Window)paletteType.GetConstructor(hidden, binder: null,
                    [typeof(MainWindowViewModel), typeof(Action), typeof(Action)], modifiers: null)!
                .Invoke([vm, null, null]);
            palette.Show();
            palette.Activate();
            var input = palette.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
            var results = palette.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "PaletteResults");
            input.Text = "#42";
            WaitFor(() => input.IsFocused && results.GetVisualDescendants().OfType<ListBoxItem>()
                .Any(row => row.IsEffectivelyVisible && ItemThreadId(row.DataContext) == thread.ThreadId &&
                    (AutomationProperties.GetName(row) == exact || row.GetVisualDescendants().OfType<Control>()
                        .Any(control => control.IsEffectivelyVisible && AutomationProperties.GetName(control) == exact))),
                "actual palette shows the same exact linked merged repository observation without any hosted request");
            palette.Close();
            palette = null;
            window.Activate();
            Pump(120);

            var branchCard = details.FindControl<Button>("ThreadDetailsCurrentBranchPullRequest")!;
            Require(!branchCard.IsEffectivelyVisible && vm.CurrentDetailsBranchPullRequest is null &&
                vm.DetailsBranchName == "feature/other" && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                vm.InspectorRecentPullRequests.Count == 1 && vm.InspectorRecentPullRequests[0].Model is
                    { Number: 42, State: "MERGED", Title: "Feature PR", Url: url, HeadRefName: "feature/current" },
                "the real mounted Details owns feature/other, independent of the explicit linked merged receipt");
            Require(store.FindLocalPullRequestThreadIds(url, project).SetEquals([thread.ThreadId]) &&
                store.ReadComposerDraft(thread.ThreadId) == "Leave the existing draft untouched." &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.ReadComposerQueue().Count == 0,
                "reading the local linked snapshot never changes the draft, association or thread");
            Console.WriteLine("native Details linked PR preflight: actual palette displays exact merged PR42, durable own link, feature/other raw branch PR null, draft and turns unchanged");

            for (var i = 0; i < 12 && !MergedDetails(); i++) Pump(40);
            if (!MergedDetails())
                Console.WriteLine("native Details linked PR old outcome: explicit merged PR42 is visible in palette but missing from the actual other-branch Details");
            Require(MergedDetails() && ProviderDetails(),
                "native Details linked PR red: actual other-branch Details must show the explicitly linked merged PR42 and GitHub provider");

            // Existing cached list withdrawal cannot keep the old merged label;
            // a newly bound same-owner receipt restores it without host access.
            vm.InspectorRecentPullRequests.Clear();
            WaitFor(() => !MergedDetails(), "retiring the current stored observation removes stale Details merged status");
            AddSnapshot();
            WaitFor(() => MergedDetails(), "rebinding the exact own cached receipt restores the linked status");
            // This synthetic repository has no hosted provider. Close the PR pane
            // before real owner switches so a background unavailable-provider read
            // cannot race the controlled re-observation into the mounted Details.
            vm.IsRightPanelOpen = false;
            var requestField = typeof(MainWindowViewModel).GetField("_workspaceRequest", hidden)!;
            var firstRequest = (int)requestField.GetValue(vm)!;
            vm.ActiveThread = neighbor;
            WaitFor(() => vm.ActiveThread?.ThreadId == neighbor.ThreadId && !MergedDetails(),
                "neighbor conversation never inherits the linked status");
            var peerRequest = (int)requestField.GetValue(vm)!;
            vm.ActiveThread = thread;
            var returnedRequest = (int)requestField.GetValue(vm)!;
            Require(vm.ActiveThread?.ThreadId == thread.ThreadId && firstRequest != peerRequest &&
                peerRequest != returnedRequest && !vm.IsRightPanelOpen,
                "real peer and return visits advance the request without issuing a hosted PR read");
            typeof(MainWindowViewModel).GetField("_activeRightPanelTab", hidden)!.SetValue(vm, "PR");
            typeof(MainWindowViewModel).GetField("_isRightPanelOpen", hidden)!.SetValue(vm, true);
            vm.IsDetailsGitAvailable = true;
            vm.DetailsBranchName = "feature/other";
            vm.CurrentDetailsBranchPullRequest = null;
            vm.InspectorRecentPullRequests.Clear();
            AddSnapshot();
            var reobserved = vm.InspectorRecentPullRequests.Single();
            var owner = reobserved.GetType().GetProperty("PaletteObservation", hidden)!.GetValue(reobserved);
            Require(owner is not null && (string?)owner.GetType().GetProperty("ProjectId")!.GetValue(owner) == project &&
                (string?)owner.GetType().GetProperty("Directory")!.GetValue(owner) == root &&
                (int)owner.GetType().GetProperty("Request")!.GetValue(owner)! == returnedRequest &&
                owner.GetType().GetProperty("Key")!.GetValue(owner) is
                    LiberCode.Core.Orchestration.ComposerPullRequestMatches.Identity { Number: 42, Repository.Path: "example/repo" },
                "controlled re-observation belongs to the exact current returning checkout and request");
            WaitFor(() => MergedDetails(), "the original exact local conversation can display its own re-observed merged receipt");
            // Model notification is an ordinary fresh cache projection, not a new
            // unlink command or remote action. A now-absent durable link cannot win.
            Require(store.SetLocalPullRequestLink(project, thread.ThreadId, url, false),
                "synthetic fixture removes only its original explicit local link");
            vm.InspectorRecentPullRequests.Clear();
            AddSnapshot();
            WaitFor(() => !MergedDetails(), "a current merged receipt cannot resurrect an explicitly removed local link");
            Require(vm.CurrentDetailsBranchPullRequest is null && !branchCard.IsEffectivelyVisible &&
                store.FindLocalPullRequestThreadIds(url, project).Count == 0 &&
                store.ReadComposerDraft(thread.ThreadId) == "Leave the existing draft untouched." &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.GetThread(neighbor.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerQueue().Count == 0,
                "passive linked indicator never rewrites branch, draft, queue, neighbor or provider state");
            Console.WriteLine("native Details linked PR accepted: merged PR42 and GitHub on other branch, stale/peer/unlink removed, no provider or draft action");

            void AddSnapshot()
            {
                var row = new PullRequestItemViewModel(snapshot);
                bind.Invoke(vm, [row, repository, root]);
                vm.InspectorRecentPullRequests.Add(row);
            }

            bool MergedDetails() => details.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.IsEffectivelyVisible && text.Bounds.Width > 0 && text.Bounds.Height > 0 &&
                ((text.Text?.Contains(exact, StringComparison.Ordinal) == true) ||
                 AutomationProperties.GetName(text)?.Contains(exact, StringComparison.Ordinal) == true));
            bool ProviderDetails() => details.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.IsEffectivelyVisible && text.Bounds.Width > 0 && text.Bounds.Height > 0 &&
                ((text.Text?.Contains("GitHub", StringComparison.Ordinal) == true) ||
                 AutomationProperties.GetName(text)?.Contains("GitHub", StringComparison.Ordinal) == true));
            static string? ItemThreadId(object? item) =>
                item?.GetType().GetProperty("ThreadId", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(item) as string;
        }
        finally
        {
            palette?.Close();
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            changeLanguage.Invoke(null, [priorLanguage]);
            fixture.Delete(recursive: true);
        }
    }
}
