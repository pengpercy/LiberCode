using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePrPrivateDraftGuards()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "pr-private-guards";
        const string repo = "github.com/owner/review";
        const string firstUrl = "https://github.com/owner/review/pull/42";
        const string prefix = "private.pr-review-draft:v1:";
        var headA = new string('a', 40);
        var headB = new string('b', 40);
        var peerHead = new string('c', 40);
        var currentHead = headA;
        var openState = "OPEN";
        var duplicate = false;
        var failedRead = false;
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var seed = new SqliteOrchestrationEngine(db);
        seed.WriteSetting("providers.enableUpdateChecks", "false");
        seed.WriteSetting("providers.configured", "[]");
        seed.WriteSetting("project.location:" + project, checkout);
        var thread = seed.CreateThread(project, "Fixture", "Current ordinary owner", Selection);
        var peer = seed.CreateThread(project, "Fixture", "Other ordinary owner", Selection);
        seed.WriteComposerDraft(thread.ThreadId, "Keep original AI draft");
        seed.WriteComposerDraft(peer.ThreadId, "Keep peer AI draft");
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        var sources = observer.ListThreads().Select(Exact).ToArray();
        var original = observer.ReadComposerDraftWriteGuard(thread.ThreadId);
        var peerOriginal = observer.ReadComposerDraftWriteGuard(peer.ThreadId);
        var reads = 0;
        var fake = new GitHubSourceControlService(new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
        {
            Require(directory == checkout, "only exact local synthetic checkout");
            if (exe == "git" && args.SequenceEqual(["remote", "-v"]))
                return Task.FromResult((0, "origin https://github.com/owner/review.git (fetch)", ""));
            if (exe == "git") return Task.FromResult((1, "", ""));
            Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                args.TakeLast(2).SequenceEqual(["--repo", repo]), "only the existing inert list route, never submission");
            Interlocked.Increment(ref reads);
            if (failedRead) return Task.FromResult((1, "", "fixture read failed"));
            var first = $$"""
                {"number":42,"title":"Guard target","state":"{{openState}}","url":"{{firstUrl}}",
                 "headRefName":"first","baseRefName":"main","headRefOid":"{{currentHead}}","body":"Observed target"}
                """;
            var other = $$"""
                {"number":43,"title":"Peer PR","state":"OPEN","url":"https://github.com/owner/review/pull/43",
                 "headRefName":"other","baseRefName":"main","headRefOid":"{{peerHead}}","body":"Observed peer"}
                """;
            return Task.FromResult((0, "[" + first + "," + other + (duplicate ? "," + first : "") + "]", ""));
        }));
        var windows = new List<(SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel)>();
        try
        {
            var a = OpenWindow();
            OpenEditor(a);
            Require(Empty(a) && Rows().Length == 0, "actual first exact private owner starts absent");
            Type(a, Summary(a), "Submitted body");
            Type(a, Comment(a), "Drafted comment");
            var before = Volatile.Read(ref reads);
            // A focused Save with primary Enter is neither Save nor global Send.
            Save(a).BringIntoView(); Pump(70);
            Require(Save(a).Focus() && Save(a).IsFocused, "actual private Save owns focus");
            PrimaryEnter(a);
            Require(Rows().Length == 0 && a.Vm.SendPromptCommand.ExecutionTask is null && Originals() &&
                Volatile.Read(ref reads) == before, "primary Enter on private Save cannot dispatch or commit");
            Press(a, Save(a));
            WaitFor(() => Rows().Length == 1, "actual first exact private save commits");
            var first = Rows().Single();
            var b = OpenWindow();
            OpenEditor(b);
            Require(Summary(b).Text == "Submitted body" && Comment(b).Text == "Drafted comment" &&
                Rows().Single() == first, "second actual independent window reads exact private raw receipt");
            Activate(a);
            Type(a, Summary(a), "Revised body");
            Press(a, Save(a));
            WaitFor(() => Rows().Single().Value != first.Value, "first actual owner revises same private summary");
            var revised = Rows().Single();
            Activate(b);
            Type(b, Comment(b), "Stale ordinary comment");
            before = Volatile.Read(ref reads);
            Press(b, Save(b));
            WaitFor(() => !Save(b).IsEffectivelyEnabled, "stale private editor refuses and disables Save");
            Require(b.Panel.FindControl<TextBlock>("PrPrivateReviewDraftStatus")?.Text is
                "私人 PR 草稿已变更或不可用。关闭后重新打开，不会覆盖已保存草稿。" or
                "The private PR draft changed or is unavailable. Close and reopen; saved text will not be overwritten.",
                "actual stale editor displays the persistent conflict, not a silent unsaved hint");
            Require(Rows().Single() == revised && Summary(b).Text == "Submitted body" &&
                Comment(b).Text == "Stale ordinary comment" && b.Vm.SendPromptCommand.ExecutionTask is null &&
                Volatile.Read(ref reads) == before && Originals(),
                "stale independent window never overwrites concurrently revised raw draft");
            Console.WriteLine("Native private PR draft guards CAS: actual independent stale window and primary Enter refuse without overwrite or Send.");

            // Both editors are reused native controls; old undo history must
            // never cross explicit PR owner or head transitions.
            Select(b, 43);
            OpenEditor(b);
            Require(Empty(b) && Rows().Single() == revised, "peer PR exact independent identity starts empty");
            UndoEmpty(b, Summary(b)); UndoEmpty(b, Comment(b));
            Type(b, Comment(b), "Peer private comment");
            Press(b, Save(b));
            WaitFor(() => Rows().Length == 2, "peer private record independently saved");
            var peerSaved = Rows().Single(row => row.Key != revised.Key);
            Select(b, 42);
            OpenEditor(b);
            Require(Summary(b).Text == "Revised body" && Comment(b).Text == "Drafted comment" &&
                Rows().Contains(peerSaved) && Rows().Contains(revised), "revisited current head restores only its own private text");
            currentHead = headB;
            Refresh(b);
            WaitFor(() => b.Vm.SelectedPullRequest is { Number: 42 } row && row.Model.HeadObject == headB &&
                !Panel(b).IsEffectivelyVisible && Empty(b), "actual changed observed head retires and scrubs previous editor");
            Replay(b, Save(b));
            Require(Rows().Length == 2 && Rows().Contains(revised), "hidden stale save replay cannot touch old head");
            OpenEditor(b);
            Require(Empty(b), "new observed head has no private draft");
            UndoEmpty(b, Summary(b)); UndoEmpty(b, Comment(b));
            Type(b, Summary(b), "New head private summary");
            Press(b, Save(b));
            WaitFor(() => Rows().Length == 3, "new observed head separately saved");
            var newHead = Rows().Single(row => row.Key != revised.Key && row.Key != peerSaved.Key);
            Require(Rows().Contains(revised) && Rows().Contains(peerSaved),
                "old head and peer PR records survive new head save exactly");
            // A Summary→Activity→Summary ABA cannot re-acquire the old
            // editor or preserve unsaved text under the same selected model.
            Type(b, Comment(b), "Unsaved before subtab visit");
            SubTab(b, "Activity");
            WaitFor(() => !Panel(b).IsEffectivelyVisible && Empty(b), "actual subtab change retires private editor");
            Replay(b, Save(b));
            SubTab(b, "Summary"); OpenEditor(b);
            Require(Summary(b).Text == "New head private summary" && string.IsNullOrEmpty(Comment(b).Text) &&
                Rows().Contains(newHead), "returning to the same Summary reopens only saved current-head fields");
            var scope = new PrPrivateDraftScope(project, checkout, "github.com", "owner/review", 42, headB);
            var receipt = observer.ReadPrivatePrDraft(scope, thread.ThreadId) ??
                throw new InvalidOperationException("Missing independently observed current private receipt.");
            Require(receipt.Raw == newHead.Value && receipt.Summary == "New head private summary",
                "direct current private receipt matches prior actual user save");
            Type(b, Summary(b), "");
            Press(b, Save(b));
            WaitFor(() => Rows().Single(row => row.Key == newHead.Key).Value != newHead.Value,
                "physical private clear explicitly saves a new empty version");
            var cleared = observer.ReadPrivatePrDraft(scope, thread.ThreadId) ??
                throw new InvalidOperationException("Missing versioned physical empty save.");
            newHead = Rows().Single(row => row.Key == newHead.Key);
            Require(cleared.Revision != receipt.Revision && cleared.Raw == newHead.Value &&
                cleared.Summary == "" && cleared.CommentBody == "", "physical clear retains a versioned empty record");
            currentHead = headA;
            Refresh(b); OpenEditor(b);
            Require(Summary(b).Text == "Revised body" && Comment(b).Text == "Drafted comment" &&
                Rows().Contains(revised) && Rows().Contains(newHead), "same PR returned to original head restores only its exact draft");
            currentHead = headB;
            Refresh(b); OpenEditor(b);
            Require(Empty(b) && Rows().Contains(newHead) && Rows().Contains(revised),
                "same PR returned to changed head restores its separately versioned empty draft");
            Console.WriteLine("Native private PR draft guards identity: actual peer PR and changed head isolated; old editor and undo retired.");

            // Current selected owner retirement; do not allow a detached
            // previous editor to write to a new conversation visit.
            Type(b, Comment(b), "Uncommitted old owner text");
            SelectConversation(b, peer.ThreadId, "Keep peer AI draft");
            WaitFor(() => b.Vm.ActiveThread?.ThreadId == peer.ThreadId && !Panel(b).IsEffectivelyVisible && Empty(b),
                "actual local owner transition scrubs uncommitted old editor");
            Replay(b, Save(b));
            Require(Rows().Length == 3 && Rows().Contains(newHead) && Originals(), "old owned Save cannot transfer to peer conversation");
            SelectConversation(b, thread.ThreadId, "Keep original AI draft");
            b.Vm.SelectInspectorTabCommand.Execute("PR");
            WaitFor(() => b.Vm.SelectedPullRequest?.Number == 42, "original current local owner observed again");
            openState = "CLOSED";
            Refresh(b);
            WaitFor(() => b.Vm.SelectedPullRequest is { Number: 42 } closed && !closed.Model.IsObservedOpenForDisplay &&
                !Affordance(b).IsEffectivelyVisible, "closed observed PR has no private editor");
            openState = "OPEN";
            duplicate = true;
            Refresh(b);
            WaitFor(() => b.Vm.SelectedPullRequest is { Number: 42 } ambiguous &&
                ambiguous.GetType().GetProperty("HasUnambiguousPrSeenHeadObservation", hidden)?.GetValue(ambiguous) is false &&
                !Affordance(b).IsEffectivelyVisible, "actual ambiguous raw PR observation refuses private editor");
            duplicate = false;
            failedRead = true;
            Refresh(b);
            WaitFor(() => b.Vm.SelectedPullRequest is null && !Affordance(b).IsEffectivelyVisible,
                "failed/offline observation has no live private editor");
            failedRead = false;
            Require(Rows().Length == 3 && Rows().Contains(newHead) && Rows().Contains(revised) &&
                Rows().Contains(peerSaved) && Originals(), "foreign, closed, duplicate and missing observation preserve every private record");
            Console.WriteLine("Native private PR draft guards owner: actual owner retirement, closed/duplicate/offline observations and stale replay refuse.");

            // Independent durable controls use the exact synthetic head
            // that was actually observed and saved above; no product route
            // opens files or creates provider/submission authority.
            Require(cleared.Revision != receipt.Revision && cleared.Raw is not null &&
                observer.TrySavePrivatePrDraft(receipt, thread.ThreadId, "stale", "") is null &&
                observer.TrySavePrivatePrDraft(new(scope, null, "", "", null), thread.ThreadId, "absent ABA", "") is null &&
                observer.ReadPrivatePrDraft(scope, thread.ThreadId) == cleared,
                "versioned empty record rejects stale and absent ABA receipts");
            SetRaw(newHead.Key, "{malformed");
            Require(observer.ReadPrivatePrDraft(scope, thread.ThreadId) is null &&
                observer.TrySavePrivatePrDraft(cleared, thread.ThreadId, "overwrite", "") is null &&
                Rows().Single(row => row.Key == newHead.Key).Value == "{malformed",
                "malformed present record cannot be treated as missing or overwritten");
            var malformedUnicode = cleared.Raw!.Replace("\"summary\":\"\"", "\"summary\":\"\\uD800\"", StringComparison.Ordinal);
            Require(malformedUnicode != cleared.Raw, "the actual empty private JSON is modified only by an escaped lone surrogate");
            SetRaw(newHead.Key, malformedUnicode);
            Require(observer.ReadPrivatePrDraft(scope, thread.ThreadId) is null &&
                observer.TrySavePrivatePrDraft(cleared, thread.ThreadId, "overwrite", "") is null &&
                Rows().Single(row => row.Key == newHead.Key).Value == malformedUnicode,
                "malformed escaped UTF-16 private record fails closed without throw or overwrite");
            var oversized = new string('x', 70000);
            SetRaw(newHead.Key, oversized);
            Require(observer.ReadPrivatePrDraft(scope, thread.ThreadId) is null &&
                observer.TrySavePrivatePrDraft(new(scope, null, "", "", null), thread.ThreadId, "overwrite", "") is null &&
                Rows().Single(row => row.Key == newHead.Key).Value == oversized,
                "oversized present record is not materialized by core nor treated as absent");
            SetRaw(newHead.Key, cleared.Raw!);
            seed.WriteSetting("project.settings:" + project, "{\"archived\":false,\"worktreeIdleDays\":\"bad\"}");
            Require(observer.ReadPrivatePrDraft(scope, thread.ThreadId) is null &&
                observer.TrySavePrivatePrDraft(cleared, thread.ThreadId, "bad config", "") is null &&
                Rows().Single(row => row.Key == newHead.Key).Value == cleared.Raw,
                "malformed typed project config cannot grant durable local draft ownership");
            seed.WriteSetting("project.settings:" + project, "{}");
            Require(observer.ReadPrivatePrDraft(scope, thread.ThreadId) == cleared &&
                Rows().Contains(revised) && Rows().Contains(peerSaved) && Originals(),
                "restored valid private owner sees exact blank revision and untouched peers");
            Console.WriteLine("Native private PR draft guards durable: versioned empty ABA, malformed/oversized raw and malformed project configuration refuse overwrite.");
            Console.WriteLine("Native private PR draft guards accepted: exact physical peer/head/owner, independent stale CAS and durable malformed/empty controls; no submission.");
        }
        finally
        {
            foreach (var w in windows.AsEnumerable().Reverse())
            {
                w.Main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(w.Vm, null);
                w.Store.Dispose();
            }
        }

        (SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) OpenWindow()
        {
            var store = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId), IsSidebarOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
            var main = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            var result = (store, vm, main, main.FindControl<RightPanelTabs>("Inspector")!);
            windows.Add(result);
            main.Show(); main.Activate(); Pump(150);
            SelectConversation(result, peer.ThreadId, "Keep peer AI draft");
            SelectConversation(result, thread.ThreadId, "Keep original AI draft");
            Require(ReferenceEquals(vm.ActiveThread, vm.Threads.Single(record => record.ThreadId == thread.ThreadId)) &&
                vm.ComposerText == "Keep original AI draft" && Originals(),
                "actual independent window peer-return selection owns canonical record before PR open");
            vm.SelectInspectorTabCommand.Execute("PR");
            WaitFor(() => vm.SelectedPullRequest is { Number: 42 } row && row.Model.HeadObject == currentHead &&
                row.Model.IsObservedOpenForDisplay && vm.IsPrSummarySubTab && vm.Providers.Count == 0,
                "actual independent window receives exact previously admitted open PR");
            return result;
        }
        void SelectConversation((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w,
            string id, string draft)
        {
            var sidebar = w.Main.FindControl<WorkspaceSidebar>("Sidebar")!;
            Button? Row() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow owner && owner.Thread.ThreadId == id &&
                button.Bounds.Width > 0 && button.Bounds.Height > 0);
            WaitFor(() => Row() is not null, "actual ordinary local sidebar destination row mounted");
            Press(w, Row()!);
            WaitFor(() => w.Vm.ActiveThread?.ThreadId == id &&
                ReferenceEquals(w.Vm.ActiveThread, w.Vm.Threads.Single(record => record.ThreadId == id)) &&
                w.Vm.ComposerText == draft && Originals(),
                "physical sidebar selection owns exact canonical VM record and original draft");
        }
        void Activate((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w)
        {
            w.Main.Activate(); Pump(100);
            Require(w.Main.IsActive && Originals(), "actual independent window foreground owner");
        }
        void OpenEditor((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w)
        {
            Activate(w);
            WaitFor(() => Affordance(w).IsEffectivelyVisible && Affordance(w).IsEffectivelyEnabled,
                "actual exact current private draft affordance mounted");
            Press(w, Affordance(w));
            WaitFor(() => Panel(w).IsEffectivelyVisible && Summary(w).IsEffectivelyVisible &&
                Comment(w).IsEffectivelyVisible, "actual scoped private fields mounted");
        }
        void Select((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w, int number)
        {
            Activate(w);
            var back = w.Panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, w.Vm.BackToPullRequestListCommand));
            Press(w, back);
            WaitFor(() => w.Vm.SelectedPullRequest is null, "actual back to loaded PR list");
            var button = w.Panel.GetVisualDescendants().OfType<Button>().Single(candidate =>
                candidate.IsEffectivelyVisible && ReferenceEquals(candidate.Command, w.Vm.SelectPullRequestCommand) &&
                candidate.CommandParameter is PullRequestItemViewModel row && row.Number == number);
            Press(w, button);
            WaitFor(() => w.Vm.SelectedPullRequest?.Number == number && !Panel(w).IsEffectivelyVisible,
                "actual physical selected peer/current PR retires previous editor");
        }
        void SubTab((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w,
            string tab)
        {
            var button = w.Panel.GetVisualDescendants().OfType<Button>().Single(candidate =>
                candidate.IsEffectivelyVisible && ReferenceEquals(candidate.Command, w.Vm.SelectPullRequestSubTabCommand) &&
                Equals(candidate.CommandParameter, tab));
            Press(w, button);
            WaitFor(() => w.Vm.ActivePullRequestSubTab == tab, "actual physical PR subtab changed");
        }
        void Refresh((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w)
        {
            Activate(w);
            var method = typeof(MainWindowViewModel).GetMethod("RefreshLiveInspectorCore", hidden)!;
            var previous = w.Vm.SelectedPullRequest;
            var before = Volatile.Read(ref reads);
            var task = (Task)method.Invoke(w.Vm, [null])!;
            WaitFor(() => task.IsCompleted && Volatile.Read(ref reads) > before &&
                !ReferenceEquals(previous, w.Vm.SelectedPullRequest), "existing inert read settles exact new observation");
            task.GetAwaiter().GetResult(); Pump(80);
        }
        void Type((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w, TextBox box, string value)
        {
            box.BringIntoView(); Pump(70);
            Require(box.Focus() && box.IsFocused, "actual private field owns physical input");
            w.Main.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            w.Main.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            if (value.Length == 0)
            {
                w.Main.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                w.Main.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            }
            else w.Main.KeyTextInput(value);
            WaitFor(() => (box.Text ?? "") == value, "physical text exactly replaces private field only");
        }
        void UndoEmpty((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w, TextBox box)
        {
            box.BringIntoView(); Pump(70); Require(box.Focus(), "fresh exact private editor focus");
            w.Main.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
            w.Main.KeyRelease(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
            Pump(60); Require(string.IsNullOrEmpty(box.Text), "physical undo cannot reveal previous owner private text");
        }
        void PrimaryEnter((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w)
        {
            w.Main.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, "\r");
            w.Main.KeyRelease(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, "\r"); Pump(70);
        }
        void Press((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w, Button button)
        {
            button.BringIntoView(); Pump(90);
            var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), w.Main)
                ?? throw new InvalidOperationException("No actual button position.");
            Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                w.Main.InputHitTest(at) is Visual hit &&
                (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)), "actual owned button hit");
            w.Main.MouseMove(at); w.Main.MouseDown(at, MouseButton.Left); w.Main.MouseUp(at, MouseButton.Left); Pump(100);
        }
        void Replay((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w, Button button)
        {
            Require(!button.IsEffectivelyVisible, "stale button hidden before inert replay");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(60);
            Require(w.Vm.SendPromptCommand.ExecutionTask is null, "hidden stale control cannot reach Send");
        }
        static Button Affordance((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w) =>
            w.Panel.FindControl<Button>("PrPrivateReviewDraftButton")!;
        static StackPanel Panel((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w) =>
            w.Panel.FindControl<StackPanel>("PrPrivateReviewDraftPanel")!;
        static TextBox Summary((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w) =>
            w.Panel.FindControl<TextBox>("PrPrivateReviewSummary")!;
        static TextBox Comment((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w) =>
            w.Panel.FindControl<TextBox>("PrPrivateCommentBody")!;
        static Button Save((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w) =>
            w.Panel.FindControl<Button>("PrPrivateReviewDraftSave")!;
        static bool Empty((SqliteOrchestrationEngine Store, MainWindowViewModel Vm, MainWindow Main, RightPanelTabs Panel) w) =>
            string.IsNullOrEmpty(Summary(w).Text) && string.IsNullOrEmpty(Comment(w).Text);
        static string Exact(ThreadRecord record) => JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ThreadRecord);
        bool Originals() => observer.ListThreads().Select(Exact).SequenceEqual(sources) &&
            observer.ReadComposerDraftWriteGuard(thread.ThreadId) == original &&
            observer.ReadComposerDraftWriteGuard(peer.ThreadId) == peerOriginal &&
            observer.ReadComposerQueue().Count == 0 && !Directory.EnumerateFileSystemEntries(checkout).Any();
        (string Key, string Value)[] Rows()
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "SELECT key,value FROM app_settings WHERE substr(key,1,length($prefix))=$prefix ORDER BY key;";
            command.Parameters.AddWithValue("$prefix", prefix);
            using var reader = command.ExecuteReader();
            var rows = new List<(string, string)>();
            while (reader.Read()) rows.Add((reader.GetString(0), reader.GetString(1)));
            return rows.ToArray();
        }
        void SetRaw(string key, string value)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = db, Pooling = false }.ToString());
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "UPDATE app_settings SET value=$value WHERE key=$key;";
            command.Parameters.AddWithValue("$key", key); command.Parameters.AddWithValue("$value", value);
            Require(command.ExecuteNonQuery() == 1, "only private disposable fixture raw row changed for negative control");
        }
    }
}
