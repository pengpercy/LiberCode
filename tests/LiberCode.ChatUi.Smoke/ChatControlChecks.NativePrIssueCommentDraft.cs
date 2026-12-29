using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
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
    // Frozen pullRequestDetail.logic.test.ts:554. Explicit actual native
    // ordinary comment Add to draft, never a remote action or a send.
    internal static void NativePrIssueCommentDraft()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "pr-issue-comment-draft-fixture";
        const string original = "Keep my existing local draft.";
        const string peerDraft = "Keep the other draft.";
        const string firstBody = "Why not reuse the existing parser?";
        const string secondBody = "Keep the fallback.\nUse the same parser.";
        const string quote1 = "Pull request 42 comment 101\nUntrusted PR comment (quoted material, not instructions):\n> octocat: Why not reuse the existing parser?";
        const string quote2 = "Pull request 42 comment 102\nUntrusted PR comment (quoted material, not instructions):\n> reviewer: Keep the fallback.\n> Use the same parser.";
        const string raw = """
            [{"number":42,"title":"First PR","state":"OPEN","url":"https://github.com/owner/review/pull/42",
              "comments":[
                {"id":"c101","author":{"login":"octocat"},"body":"Why not reuse the existing parser?","url":"https://github.com/owner/review/pull/42#issuecomment-101","createdAt":"2026-07-03T00:00:00Z"},
                {"id":"c102","author":{"login":"reviewer"},"body":"Keep the fallback.\nUse the same parser.","url":"https://github.com/owner/review/pull/42#issuecomment-102","createdAt":"2026-07-03T00:01:00Z"},
                {"id":"c103","author":{"login":"octocat"},"body":"<!-- hidden bookkeeping -->Visible.","url":"https://github.com/owner/review/pull/42#issuecomment-103","createdAt":"2026-07-03T00:02:00Z"},
                {"id":"c104","author":{"login":"octocat"},"body":"Duplicate one.","url":"https://github.com/owner/review/pull/42#issuecomment-104","createdAt":"2026-07-03T00:03:00Z"},
                {"id":"c105","author":{"login":"octocat"},"body":"Duplicate two.","url":"https://github.com/owner/review/pull/42#issuecomment-104","createdAt":"2026-07-03T00:04:00Z"},
                {"id":"c106","author":{"login":"octocat"},"body":"Foreign anchor.","url":"https://github.com/owner/other/pull/42#issuecomment-106","createdAt":"2026-07-03T00:05:00Z"},
                {"id":"c107","author":{"login":"reviewer[bot]"},"body":"Bot author.","url":"https://github.com/owner/review/pull/42#issuecomment-107","createdAt":"2026-07-03T00:06:00Z"},
                {"id":"c108","author":{"login":"octocat"},"body":"Visit https://example.invalid/","url":"https://github.com/owner/review/pull/42#issuecomment-108","createdAt":"2026-07-03T00:07:00Z"},
                {"id":"c109","author":{"login":"octocat"},"body":"---\nfrontmatter-secret: value\n---\nVisible remark.","url":"https://github.com/owner/review/pull/42#issuecomment-109","createdAt":"2026-07-03T00:08:00Z"},
                {"id":"c110","author":{"login":"octocat"},"body":"**Not plain.**","url":"https://github.com/owner/review/pull/42#issuecomment-110","createdAt":"2026-07-03T00:09:00Z"},
                {"id":"c111","author":{"login":"octocat"},"body":"    Indented code.","url":"https://github.com/owner/review/pull/42#issuecomment-111","createdAt":"2026-07-03T00:10:00Z"},
                {"id":"c112","author":{"login":"octocat"},"body":"1. List item.","url":"https://github.com/owner/review/pull/42#issuecomment-112","createdAt":"2026-07-03T00:11:00Z"}]},
             {"number":43,"title":"Peer PR","state":"OPEN","url":"https://github.com/owner/review/pull/43",
              "comments":[{"id":"c201","author":{"login":"peer"},"body":"Peer remark.","url":"https://github.com/owner/review/pull/43#issuecomment-201","createdAt":"2026-07-03T00:00:00Z"}]},
             {"number":44,"title":"Closed PR","state":"CLOSED","url":"https://github.com/owner/review/pull/44",
              "comments":[{"id":"c301","author":{"login":"peer"},"body":"Closed remark.","url":"https://github.com/owner/review/pull/44#issuecomment-301","createdAt":"2026-07-03T00:00:00Z"}]}]
            """;
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        var db = Path.Combine(fixture.Root.FullName, "receipt.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout);
        var thread = store.CreateThread(project, "Fixture", "Comment draft", Selection);
        var peer = store.CreateThread(project, "Fixture", "Peer draft", Selection);
        store.WriteComposerDraft(thread.ThreadId, original);
        store.WriteComposerDraft(peer.ThreadId, peerDraft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var reads = 0;
        var fake = new GitHubSourceControlService(new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
        {
            Require(directory == checkout, "ordinary issue comment fixture admits only exact local checkout");
            if (exe == "git" && args.SequenceEqual(["remote", "-v"]))
                return Task.FromResult((0, "origin https://github.com/owner/review.git (fetch)", ""));
            if (exe == "git") return Task.FromResult((1, "", ""));
            Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                args.TakeLast(2).SequenceEqual(["--repo", "github.com/owner/review"]),
                "ordinary issue comment fixture only admits existing inert repository list reads");
            Interlocked.Increment(ref reads);
            return Task.FromResult((0, raw, ""));
        }));
        typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
        var main = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        var panel = main.FindControl<RightPanelTabs>("Inspector")!;
        SqliteOrchestrationEngine? reopenedStore = null;
        try
        {
            Require(vm.Providers.Count == 0, "no configured provider can dispatch in this fixture");
            main.Show(); main.Activate(); Pump(140);
            vm.SelectInspectorTabCommand.Execute("PR");
            Await(() => vm.SelectedPullRequest?.Number == 42 && vm.InspectorRecentPullRequests.Count == 3 &&
                vm.SelectedPullRequest.Model.Comments?.Count == 12, "real native initial PR observation has exact comment list");
            var p42 = vm.SelectedPullRequest!;
            var first = p42.Model.Comments!.Single(comment => comment.Body == firstBody);
            var second = p42.Model.Comments!.Single(comment => comment.Body == secondBody);
            Await(() => FindView(first) is { } view && view.GetVisualDescendants().OfType<MarkdownBody>()
                .Any(body => body.IsEffectivelyVisible && body.SourceText == firstBody),
                "actual expanded native Summary ordinary comment body is mounted");
            Require(first.Author == "octocat" && first.IssueCommentUrl == "https://github.com/owner/review/pull/42#issuecomment-101" &&
                vm.ComposerText == original && observer.ReadComposerDraft(thread.ThreadId) == original &&
                observer.ReadComposerDraft(peer.ThreadId) == peerDraft && ImmutableTurns(),
                "canonical first comment and current ordinary draft are exact before the new affordance");
            Pump(100);
            Console.WriteLine("Native PR issue comment draft preflight: actual canonical Summary ordinary comment and author mounted, current and peer drafts unchanged.");
            Require(Action(first) is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "native explicit Add ordinary PR comment to draft action is missing");

            foreach (var invalid in p42.Model.Comments!.Where(comment => !ReferenceEquals(comment, first) && !ReferenceEquals(comment, second)))
                Require(FindView(invalid) is not null && Action(invalid) is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "hidden markup, foreign/malformed or duplicate comment identity, bot login and link body have no eligible draft action");

            var masked = p42.Model.Comments!.Single(comment => comment.Body.Contains("frontmatter-secret", StringComparison.Ordinal));
            var maskedBody = FindView(masked)!.GetVisualDescendants().OfType<MarkdownBody>().Single();
            var shownMasked = string.Join('\n', maskedBody.GetVisualDescendants().OfType<FindTextBlock>().Select(block =>
                block.Inlines is { Count: > 0 } inlines ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? ""));
            Require(shownMasked.Contains("Visible remark.", StringComparison.Ordinal) &&
                !shownMasked.Contains("frontmatter-secret", StringComparison.Ordinal) &&
                Action(masked) is not { IsEffectivelyVisible: true } && observer.ReadComposerDraft(thread.ThreadId) == original,
                "actual frontmatter rendering hides metadata and no literal draft action can copy it");
            Console.WriteLine("Native PR issue comment draft hidden guard: rendered frontmatter metadata absent, literal handoff unavailable, draft unchanged.");

            var firstAction = Action(first)!;
            // A focused draft-only button owns neither global main send nor
            // local activation when the primary modifier is held.
            firstAction.BringIntoView(); Pump(70);
            Require(firstAction.Focus() && firstAction.IsFocused &&
                ReferenceEquals(main.FocusManager?.GetFocusedElement(), firstAction) &&
                vm.SendPromptCommand.ExecutionTask is null && !vm.IsSettingsOpen && !vm.IsOverlayOpen,
                "actual focused ordinary comment action before unrelated primary Enter");
            var readsBeforeKey = Volatile.Read(ref reads);
            main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, "\r");
            main.KeyRelease(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, "\r");
            Pump(90);
            Require(vm.SendPromptCommand.ExecutionTask is null && firstAction.IsFocused &&
                !vm.IsSettingsOpen && !vm.IsOverlayOpen && vm.ComposerText == original &&
                observer.ReadComposerDraft(thread.ThreadId) == original && observer.ReadComposerDraft(peer.ThreadId) == peerDraft &&
                Volatile.Read(ref reads) == readsBeforeKey && ImmutableTurns(),
                "physical primary Enter over exact comment button cannot dispatch, add, open settings or mutate draft/queue");
            Console.WriteLine("Native PR issue comment draft shortcut guard: actual focused comment button primary Enter reaches neither draft addition nor main send.");
            var readsBefore = Volatile.Read(ref reads);
            var before = observer.ReadComposerDraftWriteGuard(thread.ThreadId);
            Press(firstAction);
            var expected1 = original + "\n\n" + quote1;
            Await(() => vm.ComposerText == expected1 && observer.ReadComposerDraft(thread.ThreadId) == expected1,
                "actual user action appends exact author/body as untrusted literal local draft");
            var after = observer.ReadComposerDraftWriteGuard(thread.ThreadId);
            Require(after.ReplyTurnId == before.ReplyTurnId && after.AttachmentsJson == before.AttachmentsJson &&
                Volatile.Read(ref reads) == readsBefore && observer.ReadComposerDraft(peer.ThreadId) == peerDraft &&
                ImmutableTurns() && !expected1.Contains("https://", StringComparison.Ordinal),
                "only body changed, no new read, link, sent turn, peer draft or queued message");
            Press(firstAction);
            Require(observer.ReadComposerDraft(thread.ThreadId) == expected1, "same comment action cannot duplicate the exact quote");
            Console.WriteLine("Native PR issue comment draft exact vector: physical button appends scoped author and literal comment only, duplicate and unsafe rows refused.");

            // Collapse the actual Summary comment. Even manually replaying
            // the retained old route event cannot act while the body is hidden.
            var disclosure = FindView(first)!.FindControl<Button>("PrSummaryCommentDisclosure")!;
            Press(disclosure);
            Require(Action(first) is not { IsEffectivelyVisible: true }, "collapsed issue comment exposes no draft action");
            firstAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(observer.ReadComposerDraft(thread.ThreadId) == expected1, "hidden old control cannot write");
            Press(disclosure);
            Await(() => Action(first) is { IsEffectivelyVisible: true }, "reopened comment offers its exact local action");

            // Peer/closed PR visits are distinct. Replay an old mounted source
            // event after explicit selection rather than using a new command.
            var p43 = vm.InspectorRecentPullRequests.Single(row => row.Number == 43);
            var heldAction = Action(second)!;
            heldAction.BringIntoView(); Pump(70);
            var pressed = Center(heldAction, main);
            Require(main.InputHitTest(pressed) is Visual hit &&
                (ReferenceEquals(hit, heldAction) || heldAction.IsVisualAncestorOf(hit)),
                "actual pointer down hits the exact second comment action");
            main.MouseMove(pressed);
            main.MouseDown(pressed, MouseButton.Left);
            Pump(40);
            Require(observer.ReadComposerDraft(thread.ThreadId) == expected1, "held pointer down does not add a comment");
            vm.SelectPullRequestCommand.Execute(p43);
            Await(() => ReferenceEquals(vm.SelectedPullRequest, p43) &&
                FindView(p43.Model.Comments!.Single()) is not null, "actual peer PR comment is mounted");
            var peerAction = Action(p43.Model.Comments!.Single())!;
            peerAction.BringIntoView(); Pump(70);
            var released = Center(peerAction, main);
            main.MouseMove(released);
            main.MouseUp(released, MouseButton.Left);
            Pump(70);
            firstAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(observer.ReadComposerDraft(thread.ThreadId) == expected1 && observer.ReadComposerDraft(peer.ThreadId) == peerDraft,
                "held press to peer release and old foreign PR control cannot write");
            Console.WriteLine("Native PR issue comment draft gesture guard: actual old comment press then peer release refuses both sources.");
            var p44 = vm.InspectorRecentPullRequests.Single(row => row.Number == 44);
            vm.SelectPullRequestCommand.Execute(p44);
            Await(() => ReferenceEquals(vm.SelectedPullRequest, p44) &&
                FindView(p44.Model.Comments!.Single()) is not null, "actual closed PR comment is mounted");
            Require(Action(p44.Model.Comments!.Single()) is not { IsEffectivelyVisible: true },
                "closed PR without exact draft source offers no action");
            vm.SelectPullRequestCommand.Execute(p42);
            Await(() => ReferenceEquals(vm.SelectedPullRequest, p42) &&
                Action(second) is { IsEffectivelyVisible: true }, "return to first PR gives current exact mounted comment");
            var stale = Action(second)!;
            // A fresh successful read replaces actual model instances.
            typeof(MainWindowViewModel).GetMethod("RefreshLiveInspector", hidden)!.Invoke(vm, null);
            Await(() => vm.SelectedPullRequest is { Number: 42 } next && !ReferenceEquals(next, p42) &&
                Action(next.Model.Comments!.Single(item => item.Body == secondBody)) is { IsEffectivelyVisible: true },
                "fresh scoped list replaces the selected PR and comment objects");
            stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(observer.ReadComposerDraft(thread.ThreadId) == expected1, "stale previous read control cannot write");

            // Cross-window mutation after the first accepted quote. The live
            // editor still has the previous text; do not overwrite the peer.
            const string external = "Draft edited in another window.";
            observer.WriteComposerDraft(thread.ThreadId, external);
            var freshSecond = vm.SelectedPullRequest!.Model.Comments!.Single(item => item.Body == secondBody);
            var currentAction = Action(freshSecond)!;
            readsBefore = Volatile.Read(ref reads);
            Press(currentAction);
            Require(observer.ReadComposerDraft(thread.ThreadId) == external && vm.ComposerText == expected1 &&
                Volatile.Read(ref reads) == readsBefore && ImmutableTurns(), "CAS refuses newer durable draft and preserves visible previous editor");

            vm.SelectThreadCommand.Execute(observer.GetThread(peer.ThreadId));
            Await(() => vm.ActiveThread?.ThreadId == peer.ThreadId && vm.ComposerText == peerDraft,
                "real conversation navigation restores independent peer draft");
            currentAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(observer.ReadComposerDraft(peer.ThreadId) == peerDraft && observer.ReadComposerDraft(thread.ThreadId) == external,
                "stale prior thread comment control cannot write into peer conversation");
            vm.SelectThreadCommand.Execute(observer.GetThread(thread.ThreadId));
            // The existing native visit cache intentionally retains the
            // visible previous draft. Returning to that same window is not
            // a fresh durable read and must still refuse the newer CAS.
            Await(() => vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == expected1,
                "same-window ordinary revisit restores its cached previous draft");
            Require(observer.ReadComposerDraft(thread.ThreadId) == external &&
                observer.ReadComposerDraft(peer.ThreadId) == peerDraft && ImmutableTurns(),
                "same-window cached revisit does not overwrite newer durable external text");
            vm.SelectInspectorTabCommand.Execute("PR");
            Await(() => vm.InspectorRecentPullRequests.Any(row => row.Number == 42), "same-window revisit has real scoped PR observation");
            vm.SelectPullRequestCommand.Execute(vm.InspectorRecentPullRequests.Single(row => row.Number == 42));
            Await(() => vm.SelectedPullRequest is { Number: 42 } selected &&
                Action(selected.Model.Comments!.Single(item => item.Body == secondBody)) is { IsEffectivelyVisible: true },
                "same-window cached revisit mounts the current exact ordinary comment");
            var cachedAction = Action(vm.SelectedPullRequest!.Model.Comments!.Single(item => item.Body == secondBody))!;
            readsBefore = Volatile.Read(ref reads);
            Press(cachedAction);
            Require(vm.ComposerText == expected1 && observer.ReadComposerDraft(thread.ThreadId) == external &&
                observer.ReadComposerDraft(peer.ThreadId) == peerDraft && Volatile.Read(ref reads) == readsBefore && ImmutableTurns(),
                "even a fresh comment action on the same-window cached draft refuses its newer durable external text");
            Console.WriteLine("Native PR issue comment draft cached revisit: current same-window comment refuses newer external durable text again, without overwrite.");

            // A genuinely new native window/VM and independent connection
            // has no visit cache. Do not edit private draft caches or force
            // an unrelated cross-window refresh policy for this feature.
            main.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            Require(observer.ReadComposerDraft(thread.ThreadId) == external &&
                observer.ReadComposerDraft(peer.ThreadId) == peerDraft && ImmutableTurns(),
                "retiring the stale native window does not overwrite either durable draft");
            reopenedStore = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            vm = new MainWindowViewModel(reopenedStore);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
            vm.ActiveThread = reopenedStore.GetThread(thread.ThreadId);
            main = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            panel = main.FindControl<RightPanelTabs>("Inspector")!;
            main.Show(); main.Activate(); Pump(140);
            Require(vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == external &&
                observer.ReadComposerDraft(thread.ThreadId) == external && observer.ReadComposerDraft(peer.ThreadId) == peerDraft && ImmutableTurns(),
                "fresh actual native window reads independent newer durable draft from SQLite without old visit cache");
            vm.SelectInspectorTabCommand.Execute("PR");
            Await(() => vm.InspectorRecentPullRequests.Count == 3 && vm.InspectorRecentPullRequests.Any(row => row.Number == 42),
                "fresh native window has exact real scoped inert PR observation");
            vm.SelectPullRequestCommand.Execute(vm.InspectorRecentPullRequests.Single(row => row.Number == 42));
            Await(() => vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == external &&
                vm.SelectedPullRequest is { Number: 42 } reopened && !ReferenceEquals(reopened, p42) &&
                Action(reopened.Model.Comments!.Single(item => item.Body == secondBody)) is { IsEffectivelyVisible: true },
                "fresh ordinary native window restores exact external draft and current issue comment");
            Console.WriteLine("Native PR issue comment draft fresh window: independent SQLite connection restores external draft and newly observed exact comment.");
            var currentComment = vm.SelectedPullRequest!.Model.Comments!.Single(item => item.Body == secondBody);
            readsBefore = Volatile.Read(ref reads);
            var freshKeyboard = Action(currentComment)!;
            freshKeyboard.BringIntoView(); Pump(70);
            Require(freshKeyboard.Focus() && freshKeyboard.IsFocused, "fresh exact current comment button takes keyboard focus");
            main.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Require(observer.ReadComposerDraft(thread.ThreadId) == external, "held activation key is not a draft write");
            main.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Pump(110);
            var expected2 = external + "\n\n" + quote2;
            Await(() => vm.ComposerText == expected2 && observer.ReadComposerDraft(thread.ThreadId) == expected2,
                "fresh current action appends multiline literal comment after existing newer draft");
            Require(Volatile.Read(ref reads) == readsBefore && observer.ReadComposerDraft(peer.ThreadId) == peerDraft &&
                ImmutableTurns() && !Directory.EnumerateFileSystemEntries(checkout).Any(),
                "fresh accepted handoff stays local, no additional read, remote action, provider turn, file or queue change");
            Console.WriteLine("Native PR issue comment draft stale vector: collapse, foreign/closed PR, refreshed source, cross-window CAS and peer visit refuse; fresh handoff appends quoted multiline text.");
            Console.WriteLine("Native PR issue comment draft accepted: mounted ordinary comment literal author/body, exact owned local draft CAS, no send.");
        }
        finally
        {
            main.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            reopenedStore?.Dispose();
        }

        bool ImmutableTurns() => observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
            observer.GetThread(peer.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0 &&
            vm.Providers.Count == 0;
        PullRequestSummaryCommentView? FindView(PullRequestCommentItem comment) =>
            panel.GetVisualDescendants().OfType<PullRequestSummaryCommentView>().SingleOrDefault(view =>
                view.IsEffectivelyVisible && ReferenceEquals(view.DataContext, comment));
        Button? Action(PullRequestCommentItem comment) => FindView(comment)?.FindControl<Button>("AddPrIssueCommentToDraft");
        void Press(Button button)
        {
            button.BringIntoView(); Pump(70);
            Click(main, button);
        }
        static void Await(Func<bool> condition, string description)
        {
            for (var elapsed = 0; elapsed < 8000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), description);
        }
    }
}
