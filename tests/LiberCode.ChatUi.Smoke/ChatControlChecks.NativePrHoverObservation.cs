using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Diagnostics;
using Avalonia.Headless;
using Avalonia.Input;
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
    // Frozen PullRequestLinkPreview.browser.test.tsx:71, already observed
    // native exact local PR metadata only. No new lookup or navigation.
    internal static void NativePrHoverObservation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "pr-hover-observation-fixture", draft = "Independent unsent draft", peerDraft = "Independent peer draft";
        const string url = "https://github.com/owner/hover/pull/1";
        const string foreign = "https://github.com/owner/elsewhere/pull/1";
        const string query = url + "?view=1";
        const string source = "Exact [#1](" + url + ") and foreign [#1](" + foreign + ") and query [#1](" + query + ").";
        const string oldResponse = """
            [{"number":1,"title":"Known title","state":"OPEN","isDraft":false,"url":"https://github.com/owner/hover/pull/1","comments":[]}]
            """;
        const string newResponse = """
            [{"number":1,"title":"Renamed title","state":"CLOSED","url":"https://github.com/owner/hover/pull/1","comments":[]}]
            """;
        const string duplicateResponse = """
            [{"number":1,"title":"Duplicate title","state":"OPEN","isDraft":false,"url":"https://github.com/owner/hover/pull/1","comments":[]},
             {"number":1,"title":"Conflicting same number","state":"CLOSED","url":"https://github.com/owner/hover/pull/1","comments":[]}]
            """;
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout);
        var thread = store.CreateThread(project, "Fixture", "PR preview", Selection);
        var turn = store.AppendTurn(thread.ThreadId, "Read these observed PRs", source, Selection);
        var peer = store.CreateThread(project, "Fixture", "Independent conversation", Selection);
        store.AppendTurn(peer.ThreadId, "Other question", "Unrelated reply.", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        store.WriteComposerDraft(peer.ThreadId, peerDraft);
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var reads = 0;
        var response = oldResponse;
        TaskCompletionSource<(int, string, string)>? next = null, held = null;
        var fake = new GitHubSourceControlService(new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
        {
            Require(directory == checkout, "only existing exact local checkout");
            if (exe == "git" && args.SequenceEqual(["remote", "-v"]))
                return Task.FromResult((0, "origin https://github.com/owner/hover.git (fetch)", ""));
            if (exe == "git") return Task.FromResult((1, "", ""));
            Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                args.TakeLast(2).SequenceEqual(["--repo", "github.com/owner/hover"]),
                "only already existing inert PR list inspection; no link action or new lookup");
            Interlocked.Increment(ref reads);
            return Interlocked.Exchange(ref next, null) is { } gate ? gate.Task : Task.FromResult((0, response, ""));
        }));
        typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        var launches = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launches.Add);
        try
        {
            Require(vm.Providers.Count == 0, "fixture has no configured provider to dispatch");
            window.Show(); window.Activate(); Pump(140);
            vm.SelectInspectorTabCommand.Execute("PR");
            WaitFor(() => vm.SelectedPullRequest is { Number: 1, Title: "Known title" } && reads == 1,
                "actual existing exact local PR list observed");
            var selected = vm.SelectedPullRequest!;
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            MarkdownBody? body = null;
            WaitFor(() => (body = timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(item =>
                item.Name == "SettledAssistantMessage" && item.IsEffectivelyVisible && item.SourceText == source &&
                item.Turn?.Record.TurnId == turn.TurnId)) is not null, "real selected completed assistant Markdown body");
            Button Link(string uri) => body!.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink") && Equals(ToolTip.GetTip(button), uri));
            var exact = Link(url);
            var wrongRepo = Link(foreign);
            var queryLink = Link(query);
            Require(launches.Count == 0 && Durable() && reads == 1 && ReferenceEquals(vm.SelectedPullRequest, selected),
                "exact canonical and noncanonical existing mounted link targets, unchanged local draft, one existing read");
            var oldTip = Hover(exact);
            Console.WriteLine("Native PR hover preflight: actual completed chat link and current known local PR, actual tooltip, one inert read.");
            if (oldTip == url) Console.WriteLine("Native PR hover OLD red: exact current observed PR link must show title and state, not URL alone.");
            Require(oldTip == "Known title\n" + selected.StateLabel + "\n" + url,
                "Native PR hover OLD red: exact current observed PR link must show title and state, not URL alone.");
            Require(reads == 1 && launches.Count == 0 && Durable(), "hover itself cannot fetch, open or alter draft");
            var realCloses = 0;
            void ObserveActualClose(object? sender, AvaloniaPropertyChangedEventArgs args)
            {
                if (args.Property == ToolTip.IsOpenProperty && !ToolTip.GetIsOpen(exact)) realCloses++;
            }
            exact.PropertyChanged += ObserveActualClose;
            try
            {
                Require(Hover(exact, afterLeaving: () => Require(realCloses > 0 && !ToolTip.GetIsOpen(exact) &&
                    Equals(ToolTip.GetTip(exact), url),
                    "actual IsOpen=false retirement restores original literal URL before rehover")) == oldTip &&
                    reads == 1 && launches.Count == 0 && Durable(),
                    "fresh physical rehover restores rich metadata only from current exact receipt");
            }
            finally { exact.PropertyChanged -= ObserveActualClose; }
            Console.WriteLine("Native PR hover lifecycle: actual IsOpen=false retires rich text; physical rehover reads the same current receipt.");

            held = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref next, held);
            Refresh();
            WaitFor(() => reads == 2 && !ToolTip.GetIsOpen(exact) && Equals(ToolTip.GetTip(exact), url),
                "explicit existing refresh retires old open rich tooltip before new read completes");
            Require(!held.Task.IsCompleted && Hover(exact) == url && reads == 2,
                "actual hover while refresh is genuinely held reveals only original URL, never stale metadata or extra fetch");
            held.TrySetResult((0, newResponse, ""));
            WaitFor(() => vm.SelectedPullRequest is { Number: 1, Title: "Renamed title", IsClosed: true } current &&
                !ReferenceEquals(current, selected), "actual refreshed state and title replaces old same PR row");
            var closed = vm.SelectedPullRequest!;
            var currentTip = Hover(exact);
            Require(currentTip == "Renamed title\n" + closed.StateLabel + "\n" + url &&
                !currentTip.Contains("Known title", StringComparison.Ordinal) && reads == 2 && launches.Count == 0,
                "actual same mounted exact link reads the refreshed closed title, not older state");
            Require(Hover(wrongRepo) == foreign && Hover(queryLink) == query && reads == 2 && launches.Count == 0 && Durable(),
                "foreign or noncanonical query link stays literal URL even beside an exact current local observation");
            Console.WriteLine("Native PR hover refreshed: held refresh retires old tip, fresh closed title wins, foreign/query links stay literal, no extra read.");

            Require(Hover(exact) == currentTip, "ordinary rehover keeps current exact rich tooltip before duplicate contrast");
            response = duplicateResponse;
            Refresh();
            WaitFor(() => reads == 3 && vm.SelectedPullRequest is { Number: 1 } current && !ReferenceEquals(current, closed) &&
                !ToolTip.GetIsOpen(exact), "actual duplicate source replaces the prior accepted row and retires rich tooltip");
            Require(Hover(exact) == url && reads == 3 && launches.Count == 0 && Durable(),
                "duplicate raw PR identity refuses rich state despite deduplicated display row");

            response = newResponse;
            Refresh();
            WaitFor(() => reads == 4 && vm.SelectedPullRequest is { Number: 1, Title: "Renamed title", IsClosed: true },
                "actual fresh unambiguous PR observed again");
            Require(Hover(exact) == currentTip, "fresh unambiguous snapshot alone restores tooltip metadata");
            vm.IsRightPanelOpen = false;
            WaitFor(() => !ToolTip.GetIsOpen(exact) && Equals(ToolTip.GetTip(exact), url),
                "actual PR surface closure retires metadata without leaving old title on mounted link");
            Require(Hover(exact) == url && reads == 4 && launches.Count == 0, "closed inspector never upgrades hover from retained rows");
            vm.SelectThreadCommand.Execute(observer.GetThread(peer.ThreadId));
            WaitFor(() => vm.ActiveThread?.ThreadId == peer.ThreadId && !exact.IsAttachedToVisualTree(),
                "actual peer thread replaces old realized chat link");
            Require(!ToolTip.GetIsOpen(exact) && Equals(ToolTip.GetTip(exact), url) && reads == 4 && launches.Count == 0 && Durable(),
                "retired old control and peer switch leave original URL and durable drafts/turns untouched");
            Console.WriteLine("Native PR hover accepted: current literal local title/state only, held/foreign/duplicate/closed/peer fallback, no additional read or launch.");

            string Hover(Button button, Action? afterLeaving = null)
            {
                // Existing physical tooltip restoration fixture pattern: first
                // leave every link for a genuinely hit-owned neutral surface.
                Point? neutral = null;
                Control? neutralOwner = null;
                for (var y = 14; y < window.Bounds.Height && neutral is null; y += 19)
                    for (var x = 14; x < window.Bounds.Width; x += 31)
                    {
                        var candidate = new Point(x, y);
                        if (window.InputHitTest(candidate) is not Control hit ||
                            hit.GetSelfAndVisualAncestors().OfType<Control>().Any(control => ToolTip.GetTip(control) is not null)) continue;
                        neutral = candidate;
                        neutralOwner = hit;
                        break;
                    }
                Require(neutral is not null && neutralOwner is not null, "actual neutral chat surface has no tooltip");
                window.MouseMove(neutral!.Value);
                WaitFor(() => ReferenceEquals(window.InputHitTest(neutral.Value), neutralOwner) && neutralOwner!.IsPointerOver &&
                    new[] { exact, wrongRepo, queryLink }.All(link => !link.IsPointerOver && !ToolTip.GetIsOpen(link)),
                    "real pointer leaves all three old tooltip owners before rehover");
                afterLeaving?.Invoke();
                var point = Center(button, window);
                bool OwnsHit() => window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit));
                Require(OwnsHit(), "actual mounted chat link owns physical hover hit");
                window.MouseMove(point);
                WaitFor(() => OwnsHit() && button.IsPointerOver, "actual physical hover enters exact link");
                if (!ToolTip.GetIsOpen(button)) RunTimerLoop();
                WaitFor(() => ToolTip.GetIsOpen(button) && button.GetValue(ToolTipDiagnostics.ToolTipProperty) is
                    ToolTip { IsEffectivelyVisible: true, Content: string value } && Equals(value, ToolTip.GetTip(button)),
                    "actual native tooltip opens with current literal tip, not a stale competing popup");
                return (string)((ToolTip)button.GetValue(ToolTipDiagnostics.ToolTipProperty)!).Content!;
            }
            bool Durable() => observer.ReadComposerDraft(thread.ThreadId) == draft && observer.ReadComposerDraft(peer.ThreadId) == peerDraft &&
                observer.GetThread(thread.ThreadId)!.Turns is [var saved] && saved.TurnId == turn.TurnId && saved.AssistantMarkdown == source &&
                observer.GetThread(peer.ThreadId)!.Turns.Count == 1;
            void Refresh() => typeof(MainWindowViewModel).GetMethod("RefreshLiveInspector", hidden)!.Invoke(vm, null);
        }
        finally
        {
            held?.TrySetResult((1, "", "fixture closed"));
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
