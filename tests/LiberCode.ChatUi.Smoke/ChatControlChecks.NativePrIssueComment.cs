using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
    // PullRequestTimelineTab.browser.test.tsx:102, issue-comment only. The native
    // panel already has these comments; no review threads or commits are synthesized.
    internal static void NativePrIssueComment()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string url = "https://github.com/owner/repo/pull/7";
        const string target = url + "#issuecomment-123";
        const string foreign = "https://github.com/other/repo/pull/7#issuecomment-123";
        var filler = string.Join(",", Enumerable.Range(1, 32).Select(i => $$"""{"id":"c{{i}}","body":"Earlier {{i}}"}"""));
        var raw = $$"""
            [{"number":7,"title":"Issue links","state":"OPEN","url":"{{url}}","body":"[Description link]({{target}})",
              "comments":[
                {"id":"source","body":"[Linked reply]({{target}}) [Other repo]({{foreign}}) [Duplicate]({{url}}#issuecomment-300)"},
                {"id":"another","body":"Identical words","url":"{{url}}#issuecomment-124"},
                {"id":"dup-a","body":"First duplicate","url":"{{url}}#issuecomment-300"},
                {"id":"dup-b","body":"Second duplicate","url":"{{url}}#issuecomment-300"},
                {{filler}},
                {"id":"linked","body":"Identical words","url":"{{target}}"}
              ]}]
            """;
        var temp = Directory.CreateTempSubdirectory("libercode-pr-issue-link-");
        var ghRepo = Environment.GetEnvironmentVariable("GH_REPO");
        var ghHost = Environment.GetEnvironmentVariable("GH_HOST");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Environment.SetEnvironmentVariable("GH_HOST", null);
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.db"));
            var checkout = temp.CreateSubdirectory("checkout").FullName;
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:anchor", checkout);
            var thread = store.CreateThread("anchor", "Fixture", "PR", Selection);
            store.WriteComposerDraft(thread.ThreadId, "Unsent.");
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var reads = 0;
            var machine = new ProjectMachine(command: (directory, executable, args, _, _, _) =>
            {
                Require(directory == checkout, "only the dedicated PR anchor fixture checkout may be queried");
                if (executable == "git" && args.SequenceEqual(["remote", "-v"]))
                    return Task.FromResult((0, "origin https://github.com/owner/repo.git (fetch)", ""));
                if (executable == "git") return Task.FromResult((1, "", ""));
                Require(executable == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.TakeLast(2).SequenceEqual(["--repo", "github.com/owner/repo"]),
                    "loaded, foreign or ambiguous comment links must never start a targeted PR read");
                Interlocked.Increment(ref reads);
                return Task.FromResult((0, raw, ""));
            });
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!
                .SetValue(vm, new GitHubSourceControlService(machine));
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 760, Height = 760, Content = panel };
            var launches = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launches.Add);
            try
            {
                window.Show();
                window.Activate();
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => Volatile.Read(ref reads) > 0 && vm.IsRightPanelOpen && vm.IsPullRequestTab &&
                    vm.SelectedPullRequest is { Number: 7 } selected && selected.Url == url &&
                    selected.Comments.Count == 37 && selected.ThreadLinkAction.Length > 0,
                    "the real offline PR list projects its authentic loaded open PR and exact comments");
                var row = vm.SelectedPullRequest!;
                var firstRead = Volatile.Read(ref reads);
                var scroll = panel.FindControl<ScrollViewer>("InspectorPullRequestScroll")!;
                Click(window, scroll.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && ReferenceEquals(b.Command, vm.SelectPullRequestSubTabCommand) &&
                    Equals(b.CommandParameter, "Activity")));
                Require(vm.IsPrActivitySubTab && row.Comments.Count == 37 && row.ThreadLinkAction.Length > 0,
                    "the current local PR is bound and its actual Activity card list is loaded");
                var link = Link("Linked reply");
                var reply = Reply();
                Require(Y(link) > 0 && Y(link) < scroll.Viewport.Height && Y(reply) > scroll.Viewport.Height &&
                    !reply.IsFocused && launches.Count == 0, "the real link is clickable and its distinct reply starts below the viewport");
                Click(window, link, 220);
                Require(launches.Count == 0 && Revealed(reply),
                    $"PR Activity link must reveal and focus its own offscreen issue comment (browser={launches.Count}, focused={reply.IsFocused})");
                Pump(140);
                Require(Revealed(reply), "read-position restoration does not undo the explicit reveal");

                scroll.Offset = default;
                Pump(140);
                Click(window, Link("Other repo"));
                Click(window, Link("Duplicate"));
                Require(launches.Select(u => u.OriginalString).SequenceEqual([foreign, url + "#issuecomment-300"]) &&
                    scroll.Offset.Y < 1 && !reply.IsFocused, "foreign and ambiguous anchors retain only the existing browser handoff");

                Click(window, scroll.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && ReferenceEquals(b.Command, vm.SelectPullRequestSubTabCommand) &&
                    Equals(b.CommandParameter, "Summary")));
                var description = Link("Description link");
                description.BringIntoView();
                Pump(140);
                Require(vm.IsPrSummarySubTab && Y(Reply()) > scroll.Viewport.Height, "the summary has its own offscreen copy");
                Click(window, description, 220);
                Require(Revealed(Reply()) && launches.Count == 2 && ReferenceEquals(row, vm.SelectedPullRequest) &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.ReadComposerDraft(thread.ThreadId) == "Unsent." &&
                    Volatile.Read(ref reads) == firstRead,
                    "the description reveals only the visible summary card and never sends or modifies the draft");

                Button Link(string label) => scroll.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.IsEffectivelyVisible && b.Classes.Contains("chatWebLink") && AutomationProperties.GetName(b) == label);
                MarkdownBody Reply() => scroll.GetVisualDescendants().OfType<MarkdownBody>()
                    .Single(m => m.IsEffectivelyVisible && ReferenceEquals(m.DataContext, row.Comments[^1]));
                double Y(Control c) => c.TranslatePoint(default, scroll)!.Value.Y;
                bool Revealed(MarkdownBody m) => m.IsFocused && m.SourceText == "Identical words" &&
                    scroll.Offset.Y > 0 && Y(m) >= -1 && Y(m) + m.Bounds.Height <= scroll.Viewport.Height + 1;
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
