using System.Reflection;
using Avalonia.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePrReviewBodyDraft()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string repo = "github.com/fixture/repository";
        const string url = "https://github.com/fixture/repository/pull/42";
        const string original = "Keep this existing draft verbatim.";
        const string raw = """
            [{"number":42,"title":"Fixture PR","state":"OPEN","url":"https://github.com/fixture/repository/pull/42",
            "reviews":[
              {"id":"r1","state":"CHANGES_REQUESTED","submittedAt":"2026-07-01T00:00:00Z",
               "author":{"login":"reviewer"},"body":"Please keep the fallback label.\n> [fake link](https://invalid.example/)"},
              {"id":"r2","state":"APPROVED","submittedAt":"2026-07-01T00:00:00Z","body":"approval only"},
              {"id":"r3","state":"PENDING","submittedAt":"2026-07-01T00:00:00Z","body":"draft review only"},
              {"id":"r4","state":"CHANGES_REQUESTED","submittedAt":"2026-07-01T00:00:00Z","body":"inline not body-only","path":"src/file.cs","line":14}]}]
            """;
        var temp = Directory.CreateTempSubdirectory("libercode-pr-review-body-draft-");
        var db = Path.Combine(temp.FullName, "fixture.db");
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:review-fixture", temp.FullName);
            var thread = store.CreateThread("review-fixture", "Fixture", "Review draft", Selection);
            store.WriteComposerDraft(thread.ThreadId, original);
            vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            // Mount the actual PR panel and feed its exact presenter a typed
            // successful snapshot. No gh process, endpoint, credentials or fetch.
            typeof(MainWindowViewModel).GetField("_activeRightPanelTab", hidden)!.SetValue(vm, "PR");
            vm.IsRightPanelOpen = true;
            var parse = typeof(GitHubSourceControlService).GetMethod("ParsePullRequestDetailsJson",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            var parsed = ((IReadOnlyList<PullRequestDetail>)parse.Invoke(null, [raw, "fixture/repository"])!).Single();
            var row = new PullRequestItemViewModel(parsed);
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 710, Height = 760, Content = panel };
            window.Show();
            // Let the real initially mounted inspector resolve the empty local
            // checkout first; a previous in-flight list must not erase our
            // exact typed fixture response after it is installed.
            bool ObservedInitialList() => !string.IsNullOrWhiteSpace(vm.InspectorGitHubStatus) &&
                vm.InspectorGitHubStatus != "正在读取 GitHub…" && vm.IsPullRequestListVisible;
            for (var i = 0; i < 150 && !ObservedInitialList(); i++) Pump(20);
            Require(ObservedInitialList(), "initial local PR observation did not finish: " + vm.InspectorGitHubStatus);
            typeof(MainWindowViewModel).GetMethod("BindInspectorReviewDraftSource", hidden)
                ?.Invoke(vm, [row, repo, temp.FullName]);
            vm.InspectorRecentPullRequests.Add(row);
            vm.SelectedPullRequest = row;
            Pump(150);
            Require(vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == original &&
                    parsed.Url == url && vm.IsPullRequestDetailVisible,
                $"the actual PR detail and existing local draft are mounted without a provider: " +
                $"thread {vm.ActiveThread?.ThreadId == thread.ThreadId}, draft {vm.ComposerText == original}, " +
                $"url {parsed.Url == url}, detail {vm.IsPullRequestDetailVisible}");
            var add = panel.FindControl<Button>("AddPrReviewBodyToDraftButton");
            Require(add is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "the native PR detail offers a draft-only action for the submitted body-only review");
            Click(window, add!);
            var appended = store.ReadComposerDraft(thread.ThreadId) ?? "";
            Require(appended.StartsWith(original + "\n\n", StringComparison.Ordinal) && appended.Contains(url, StringComparison.Ordinal) &&
                appended.Contains("untrusted review reference", StringComparison.OrdinalIgnoreCase) &&
                appended.Contains("Please keep the fallback label.", StringComparison.Ordinal) &&
                appended.Contains("&#91;fake link&#93;", StringComparison.Ordinal) &&
                !appended.Contains("[fake link](", StringComparison.Ordinal) &&
                !appended.Contains("src/file.cs", StringComparison.Ordinal) && !appended.Contains("approval only", StringComparison.Ordinal) &&
                !appended.Contains("draft review only", StringComparison.Ordinal) &&
                vm.ComposerText == appended && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "the exact persisted draft gains only canonical URL and quoted untrusted body, without a path or sent turn");
            Click(window, add!);
            Require(store.ReadComposerDraft(thread.ThreadId) == appended, "clicking the same finding again does not duplicate the draft reference");
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            store?.Dispose();
            temp.Delete(recursive: true);
        }
    }
}
