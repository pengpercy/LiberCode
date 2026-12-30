using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen pullRequestReviewStore.test.ts:39 summary and ordinary comment
    // only. Native has no observed PR line diff route; no line-note substitute,
    // submission, provider, file access or new GitHub request is exercised.
    internal static void NativePrPrivateDraftFrozen39()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "pr-private-draft-fixture";
        const string repo = "github.com/owner/review";
        const string firstUrl = "https://github.com/owner/review/pull/42";
        const string summary = "Drafted summary";
        const string comment = "Drafted comment";
        const string original = "Keep the AI conversation draft";
        const string peerDraft = "Keep the peer AI conversation draft";
        const string keyPrefix = "private.pr-review-draft:v1:";
        var head = new string('a', 40);
        var otherHead = new string('b', 40);
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var seed = new SqliteOrchestrationEngine(db);
        seed.WriteSetting("providers.enableUpdateChecks", "false");
        seed.WriteSetting("providers.configured", "[]");
        seed.WriteSetting("project.location:" + project, checkout);
        var thread = seed.CreateThread(project, "Fixture", "Current ordinary conversation", Selection);
        var peer = seed.CreateThread(project, "Fixture", "Peer ordinary conversation", Selection);
        seed.WriteComposerDraft(thread.ThreadId, original);
        seed.WriteComposerDraft(peer.ThreadId, peerDraft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        var sources = observer.ListThreads().Select(Exact).ToArray();
        var beforeDraft = observer.ReadComposerDraftWriteGuard(thread.ThreadId);
        var beforePeer = observer.ReadComposerDraftWriteGuard(peer.ThreadId);
        var reads = 0;
        var reply = $$"""
            [{"number":42,"title":"Review draft target","state":"OPEN","url":"{{firstUrl}}",
              "headRefName":"first","baseRefName":"main","headRefOid":"{{head}}","body":"Previously observed PR description",
              "comments":[{"id":"c101","author":{"login":"reviewer"},"body":"Previously observed ordinary comment.",
                "url":"{{firstUrl}}#issuecomment-101","createdAt":"2026-07-03T00:00:00Z"}]},
             {"number":43,"title":"Peer PR","state":"OPEN","url":"https://github.com/owner/review/pull/43",
              "headRefName":"second","baseRefName":"main","headRefOid":"{{otherHead}}","body":"Peer description"}]
            """;
        var fake = new GitHubSourceControlService(new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
        {
            Require(directory == checkout, "fixture admits only its exact disposable local checkout");
            if (exe == "git" && args.SequenceEqual(["remote", "-v"]))
                return Task.FromResult((0, "origin https://github.com/owner/review.git (fetch)", ""));
            if (exe == "git") return Task.FromResult((1, "", ""));
            Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                args.TakeLast(2).SequenceEqual(["--repo", repo]),
                "fixture permits only the existing inert repository list observation; never submission or real process");
            Interlocked.Increment(ref reads);
            return Task.FromResult((0, reply, ""));
        }));
        Require(PrivateRows().Length == 0 && Originals(), "private review storage initially empty; both ordinary conversation drafts exact");
        string? saved = null;
        RunWindow(reopen: false);
        Require(saved is not null && PrivateRows() is [var committed] && committed.Value == saved && Originals(),
            "retiring the first actual window cannot overwrite the exact private draft");
        RunWindow(reopen: true);
        Require(PrivateRows() is [var retained] && retained.Value == saved && Originals(),
            "fresh actual window and ordinary owner changes leave the saved private draft exactly unchanged");
        Console.WriteLine("Native private PR draft frozen 39 accepted: exact review summary and ordinary comment survive a fresh native window, no PR submission or AI draft change.");

        void RunWindow(bool reopen)
        {
            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId), IsSidebarOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
            var main = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            var panel = main.FindControl<RightPanelTabs>("Inspector")!;
            try
            {
                main.Show(); main.Activate(); Pump(140);
                Require(vm.Providers.Count == 0 && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                    vm.ComposerText == original && Originals(), "actual ordinary local owner and no configured provider");
                // Exercise the real existing selected-row route. A separately
                // materialized SQLite record is not the canonical VM owner.
                SelectConversation(peer.ThreadId, peerDraft);
                SelectConversation(thread.ThreadId, original);
                Require(ReferenceEquals(vm.ActiveThread, vm.Threads.Single(record => record.ThreadId == thread.ThreadId)) &&
                    vm.ComposerText == original && Originals(),
                    "actual peer-return sidebar selection has the canonical exact current owner, original drafts intact");
                Console.WriteLine(reopen
                    ? "Native private PR canonical owner reopened: physical peer-return sidebar selection owns the exact native record before PR observation."
                    : "Native private PR canonical owner initial: physical peer-return sidebar selection owns the exact native record before PR observation.");
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => vm.SelectedPullRequest is { Number: 42 } pr &&
                    pr.Model.IsObservedOpenForDisplay && pr.Model.HeadObject == head &&
                    pr.Url == firstUrl && vm.InspectorRecentPullRequests.Count == 2 &&
                    panel.FindControl<ScrollViewer>("InspectorPullRequestScroll") is { IsEffectivelyVisible: true },
                    "actual selected native open PR42 with exact known repository and nonzero head mounted");
                var row = vm.SelectedPullRequest!;
                var observed = row.GetType().GetProperty("HasUnambiguousPrSeenHeadObservation", hidden)
                    ?.GetValue(row) is true;
                Require(observed && row.Repository == "owner/review" &&
                    row.Model.Comments is { Count: 1 } existing &&
                    existing[0].Body == "Previously observed ordinary comment." &&
                    vm.IsPrSummarySubTab && vm.IsPullRequestTab && vm.IsRightPanelOpen &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && Originals(),
                    "exact unique live locally owned head and ordinary observed comment in actual Summary, not offline/foreign");
                WaitFor(() => panel.FindControl<MarkdownBody>("PrSummaryFootnoteBody") is
                    { IsEffectivelyVisible: true, SourceText: "Previously observed PR description" } description &&
                    description.Bounds.Width > 0 && description.Bounds.Height > 0 &&
                    description.GetVisualDescendants().OfType<FindTextBlock>().Any(block =>
                        block.IsEffectivelyVisible && block.Bounds.Height > 0 &&
                        (block.Text ?? block.Inlines?.Text) == "Previously observed PR description"),
                    "actual mounted native Summary description shows precisely the already observed PR literal");
                var readsBefore = Volatile.Read(ref reads);
                var affordance = panel.FindControl<Button>("PrPrivateReviewDraftButton");
                Console.WriteLine("Native private PR draft preflight: actual loaded open PR42 Summary and exact mounted description, observed repository/head, ordinary conversation drafts unchanged.");
                if (!reopen && affordance is null && PrivateRows().Length == 0 &&
                    Volatile.Read(ref reads) == readsBefore && Originals())
                    Console.WriteLine("Native private PR draft OLD red: actual exact open PR Summary has no private review-summary and ordinary-comment draft affordance.");
                Require(affordance is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "native private PR draft red: the actual loaded Summary must expose the private unsent draft editor");
                Press(affordance!);
                WaitFor(() => panel.FindControl<TextBox>("PrPrivateReviewSummary") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
                    panel.FindControl<TextBox>("PrPrivateCommentBody") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
                    panel.FindControl<Button>("PrPrivateReviewDraftSave") is { IsEffectivelyVisible: true },
                    "actual distinct private review-summary and ordinary-comment fields mounted");
                var summaryBox = panel.FindControl<TextBox>("PrPrivateReviewSummary")!;
                var commentBox = panel.FindControl<TextBox>("PrPrivateCommentBody")!;
                var save = panel.FindControl<Button>("PrPrivateReviewDraftSave")!;
                if (!reopen)
                {
                    Require(string.IsNullOrEmpty(summaryBox.Text) && string.IsNullOrEmpty(commentBox.Text) &&
                        PrivateRows().Length == 0, "new exact PR/head starts with two empty private fields");
                    Type(summaryBox, summary);
                    Type(commentBox, comment);
                    Require(summaryBox.Text == summary && commentBox.Text == comment &&
                        PrivateRows().Length == 0 && Originals(),
                        "actual distinct physical typed fields hold exact frozen text until explicit private save");
                    main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, "\r");
                    main.KeyRelease(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, "\r");
                    Pump(70);
                    Require(PrivateRows().Length == 0 && vm.SendPromptCommand.ExecutionTask is null &&
                        Originals() && summaryBox.Text == summary && commentBox.Text == comment,
                        "physical primary Enter in private editor does not save or reach global AI Send");
                    Press(save);
                    WaitFor(() => PrivateRows().Length == 1, "actual private-only save commits one independent SQLite key");
                    var record = PrivateRows().Single();
                    using var data = JsonDocument.Parse(record.Value);
                    var value = data.RootElement;
                    Require(value.GetProperty("summary").GetString() == summary &&
                        value.GetProperty("commentBody").GetString() == comment &&
                        value.GetProperty("projectId").GetString() == project &&
                        value.GetProperty("checkout").GetString() == checkout &&
                        value.GetProperty("repositoryHost").GetString() == "github.com" &&
                        value.GetProperty("repositoryPath").GetString() == "owner/review" &&
                        value.GetProperty("number").GetInt32() == 42 &&
                        value.GetProperty("head").GetString() == head &&
                        value.GetProperty("revision").GetString() is { Length: > 0 },
                        "independent storage contains exact private fields and observed scoped identity, not PR submission");
                    saved = record.Value;
                }
                else
                {
                    Require(summaryBox.Text == summary && commentBox.Text == comment &&
                        PrivateRows() is [var exact] && exact.Value == saved,
                        "fresh actual window independently restores both frozen private draft fields without editing");
                    Console.WriteLine("Native private PR draft reload: fresh native editor mounts exact 'Drafted summary' and 'Drafted comment' from independent SQLite.");
                }
                Require(vm.SendPromptCommand.ExecutionTask is null && Volatile.Read(ref reads) == readsBefore &&
                    vm.ComposerText == original && Originals(),
                    "opening, typing, saving and restoring private draft never trigger provider, extra PR read, AI draft, queue or checkout changes");

                void SelectConversation(string id, string draft)
                {
                    var sidebar = main.FindControl<WorkspaceSidebar>("Sidebar")!;
                    Button? Row() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Classes.Contains("threadRow") &&
                        button.DataContext is ThreadRow owner && owner.Thread.ThreadId == id &&
                        button.Bounds.Width > 0 && button.Bounds.Height > 0);
                    WaitFor(() => Row() is not null, "actual ordinary local sidebar destination row mounted");
                    Press(Row()!);
                    WaitFor(() => vm.ActiveThread?.ThreadId == id &&
                        ReferenceEquals(vm.ActiveThread, vm.Threads.Single(record => record.ThreadId == id)) &&
                        vm.ComposerText == draft && Originals(),
                        "physical sidebar selection uses its exact canonical VM record and restores original draft");
                }
                void Press(Button button)
                {
                    button.BringIntoView(); Pump(90);
                    var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), main)
                        ?? throw new InvalidOperationException("Missing actual private draft button position.");
                    Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                        main.InputHitTest(at) is Visual hit &&
                        (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                        "actual current private draft control owns physical hit point");
                    main.MouseMove(at); main.MouseDown(at, MouseButton.Left); main.MouseUp(at, MouseButton.Left); Pump(100);
                }
                void Type(TextBox box, string text)
                {
                    box.BringIntoView(); Pump(90);
                    Require(box.Focus() && box.IsFocused && box.IsKeyboardFocusWithin,
                        "actual current private draft text editor owns physical input");
                    main.KeyTextInput(text);
                    WaitFor(() => box.Text == text, "physical text reaches exact private draft field");
                }
            }
            finally
            {
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }

        static string Exact(ThreadRecord record) => JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ThreadRecord);
        bool Originals() => observer.ListThreads().Select(Exact).SequenceEqual(sources) &&
            observer.ReadComposerDraftWriteGuard(thread.ThreadId) == beforeDraft &&
            observer.ReadComposerDraftWriteGuard(peer.ThreadId) == beforePeer && observer.ReadComposerQueue().Count == 0 &&
            !Directory.EnumerateFileSystemEntries(checkout).Any();
        (string Key, string Value)[] PrivateRows()
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT key,value FROM app_settings WHERE substr(key,1,length($prefix))=$prefix ORDER BY key;";
            command.Parameters.AddWithValue("$prefix", keyPrefix);
            using var reader = command.ExecuteReader();
            var result = new List<(string, string)>();
            while (reader.Read()) result.Add((reader.GetString(0), reader.GetString(1)));
            return result.ToArray();
        }
    }
}
