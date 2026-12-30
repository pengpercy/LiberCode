using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen queries.filesystem.test.ts:118 local native analogue only.
    // The existing native archive owner denies Contents search. No remote
    // connection, grant emulation, permission change or new file authority.
    internal static void NativeFilesContentDenial118Guards()
    {
        Require(OperatingSystem.IsLinux() && ProjectContentSearch.IsSupported,
            "existing bounded local native content-search helper must be available");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-local-content-denial118-guards";
        const string query = " a match ";
        const string eligibleQuery = "match";
        const string fileName = "fixture.txt";
        const string fileText = "a match\n";
        const string sentinel = "unchanged local Contents clipboard";
        const string eligibleDraft = "Untouched eligible local draft";
        const string deniedDraft = "Untouched archived local draft";
        const string messageEn = "Workspace content search is unavailable for this conversation.";
        const string messageZh = "此会话无法搜索工作区文件内容。";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("repo");
        var file = Path.Combine(root.FullName, fileName);
        File.WriteAllText(file, fileText);
        var bytes = File.ReadAllBytes(file);
        var stamp = File.GetLastWriteTimeUtc(file);
        var database = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root.FullName);
        var eligible = store.CreateThread(project, "Fixture", "Eligible local saved thread", Selection);
        var denied = store.CreateThread(project, "Fixture", "Already archived local saved thread", Selection);
        store.AppendTurn(eligible.ThreadId, "Eligible saved prompt", "Eligible saved answer.", Selection);
        store.AppendTurn(denied.ThreadId, "Archived saved prompt", "Archived saved answer.", Selection);
        // Source is already archived before the window exists. No archive,
        // unarchive, file read grant or external action is performed by the test.
        var archivedState = new ThreadUiState(false, true, true, null, true, null, null, null);
        store.WriteThreadUiStates([new(denied.ThreadId, archivedState)]);
        store.WriteComposerDraft(eligible.ThreadId, eligibleDraft);
        store.WriteComposerDraft(denied.ThreadId, deniedDraft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var eligibleRecord = Exact(observer.GetThread(eligible.ThreadId));
        var archivedRecord = Exact(observer.GetThread(denied.ThreadId));
        var savedEligibleDraft = observer.ReadComposerDraftWriteGuard(eligible.ThreadId);
        var savedArchivedDraft = observer.ReadComposerDraftWriteGuard(denied.ThreadId);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "native fixture disables app and background updates before construction");
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        vm.ActiveThread = null;
        vm.SelectThreadCommand.Execute(vm.Threads.Single(row => row.ThreadId == denied.ThreadId));
        vm.IsRightPanelOpen = true;
        var main = new MainWindow { Width = 1250, Height = 850, DataContext = vm };
        var work = typeof(MainWindowViewModel).GetField("_projectSearchWork", hidden)
            ?? throw new InvalidOperationException("Missing existing search work owner.");
        var scope = typeof(MainWindowViewModel).GetField("_projectSearchScope", hidden)
            ?? throw new InvalidOperationException("Missing existing search scope owner.");
        try
        {
            main.Show(); main.Activate(); Pump(190);
            vm.SelectInspectorTabCommand.Execute("Files");
            var inspector = main.FindControl<RightPanelTabs>("Inspector")!;
            var mode = inspector.FindControl<ToggleButton>("FilesContentSearchModeButton")!;
            var field = inspector.FindControl<TextBox>("FilesContentSearchField")!;
            var status = inspector.FindControl<TextBlock>("FilesContentSearchStatus")!;
            var summary = inspector.FindControl<TextBlock>("FilesContentSearchSummary")!;
            var rows = inspector.FindControl<ItemsControl>("FilesContentSearchRows")!;
            var clipboard = main.Clipboard ?? throw new InvalidOperationException("Missing local native clipboard.");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            WaitFor(() => Owns(denied.ThreadId) && mode.IsEffectivelyVisible && mode.IsEffectivelyEnabled &&
                mode.IsChecked == false && !vm.CanSearchProjectContent,
                "actual mounted ordinary local Files surface on its already archived native thread owner");
            Require(Durable() && EmptyProjection(), "archived owner has no admitted Contents search work, scope, results or clipboard action");
            Press(mode, "physically enters existing Contents mode before typing");
            WaitFor(() => mode.IsChecked == true && field.IsEffectivelyVisible &&
                vm.IsFileContentSearchMode && vm.FileContentSearchQuery == "",
                "actual archived local Files owner still mounts Contents search, before any text");
            Require(Owns(denied.ThreadId) && !vm.CanSearchProjectContent && EmptyProjection() && Durable(),
                "existing exact local archived-owner boundary refuses any new Contents work before typing");
            var beforeTyping = ErrorState();
            var emptyBeforeTyping = AbsentError();

            var matchCase = inspector.FindControl<ToggleButton>("FilesContentSearchMatchCase")!;
            var wholeWord = inspector.FindControl<ToggleButton>("FilesContentSearchWholeWord")!;
            var regex = inspector.FindControl<ToggleButton>("FilesContentSearchRegex")!;
            if (matchCase.IsChecked != true) Press(matchCase, "physical native match-case option");
            if (wholeWord.IsChecked != true) Press(wholeWord, "physical native whole-word option");
            Require(matchCase.IsChecked == true && wholeWord.IsChecked == true && regex.IsChecked == false,
                "same frozen query options are physically mounted without any new content-search authority");
            Enter(field, query);
            WaitFor(() => vm.FileContentSearchQuery == query && field.Text == query,
                "actual denied native Contents field contains the exact frozen query including spaces");
            Pump(400);
            Require(Owns(denied.ThreadId) && !vm.CanSearchProjectContent && EmptyProjection() && Durable(),
                "denied local Contents query never acquires native work or scope, results and clipboard remain empty");
            var afterTyping = ErrorState();
            var emptyAfterTyping = AbsentError();
            Console.WriteLine("Native Contents denial 118 guard preflight: actual already archived local Files owner before typing and exact frozen query/options, no admitted search work or results.");

            // Existing local native selection command is used only to mount
            // another already saved ordinary owner, not to change a grant.
            vm.SelectThreadCommand.Execute(vm.Threads.Single(row => row.ThreadId == eligible.ThreadId));
            WaitFor(() => Owns(eligible.ThreadId) && vm.CanSearchProjectContent &&
                mode.IsEffectivelyVisible && field.IsEffectivelyVisible && vm.IsFileContentSearchMode,
                "same actual native Contents view now owns independently eligible ordinary local thread");
            Enter(field, eligibleQuery);
            WaitFor(() => vm.FileContentSearchQuery == eligibleQuery && work.GetValue(vm) is null &&
                scope.GetValue(vm) is not null && vm.FileContentSearchResults.Count == 1 &&
                vm.FileContentSearchResults[0] is { RelativePath: fileName, LineNumber: 1 } &&
                ResultButtons().Length == 1 && summary.IsEffectivelyVisible,
                "actual already-authorized native local Contents search mounts its exact single file result");
            var hit = vm.FileContentSearchResults.Single();
            Require(hit.Ranges.Count == 1 && hit.DisplaySnippet == "a match" && vm.FileContentSearchStatus == "" &&
                status.Text == "" && Owns(eligible.ThreadId) && Durable(),
                "ordinary eligible local positive verifies existing search and passive result ownership on the same surface");
            Console.WriteLine("Native Contents denial 118 guard positive control: actual independently eligible local search mounts exact one result and no denial.");

            vm.SelectThreadCommand.Execute(vm.Threads.Single(row => row.ThreadId == denied.ThreadId));
            WaitFor(() => Owns(denied.ThreadId) && !vm.CanSearchProjectContent && vm.IsFileContentSearchMode &&
                field.IsEffectivelyVisible && vm.FileContentSearchQuery == "" && EmptyProjection(),
                "actual return to existing archived owner retires prior eligible content results/work/scope");
            Pump(350);
            Require(Owns(denied.ThreadId) && EmptyProjection() && Durable(),
                "no stale admitted result or automatic reopen survives return to the archived owner");
            var afterOwner = ErrorState();
            var emptyAfterOwner = AbsentError();
            Console.WriteLine($"Native Contents denial 118 guard observed: before={beforeTyping}, typed={afterTyping}, owner={afterOwner}; absent={emptyBeforeTyping}/{emptyAfterTyping}/{emptyAfterOwner}.");
            if (emptyBeforeTyping && emptyAfterTyping && emptyAfterOwner)
                Console.WriteLine("Native Contents denial 118 guard actual omission: exact ineligible local mounted Contents view silently lacks denial before typing, after query and after eligible owner retirement.");
            Require(beforeTyping && afterTyping && afterOwner,
                "native local Contents denial red: actual denied owner must visibly explain unavailability before query, during query and after old owner retirement");
            Console.WriteLine("Native Contents denial 118 guard primary: actual denied/eligible/denied owners and exact immutable local state.");

            // Still-current denial remains passive without a blank feedback
            // flicker or admitted work while the user edits the denied query/options.
            var stableDenial = true;
            var blankNotifications = 0;
            vm.PropertyChanged += (_, e) =>
            {
                if (stableDenial && e.PropertyName == nameof(vm.FileContentSearchStatus) && vm.FileContentSearchStatus == "")
                    blankNotifications++;
            };
            Enter(field, query);
            Press(matchCase, "physical denied option off"); Press(matchCase, "physical denied option restored");
            Press(wholeWord, "physical denied whole-word off"); Press(wholeWord, "physical denied whole-word restored");
            ClearField(); Pump(220);
            Require(vm.FileContentSearchQuery == "" && field.Text == "" && ErrorState() && EmptyProjection() &&
                blankNotifications == 0 && matchCase.IsChecked == true && wholeWord.IsChecked == true && Owns(denied.ThreadId) && Durable(),
                "current denied physical query/options preserve one passive status with no blank feedback, work, result or mutable state");
            stableDenial = false;
            Console.WriteLine("Native Contents denial 118 guard stable: physical denied query/options and clear preserve exact status, no work or blank feedback churn.");

            Press(mode, "physical leaves Contents for filename mode");
            WaitFor(() => !vm.IsFileContentSearchMode && mode.IsChecked == false && AbsentError() &&
                !status.IsEffectivelyVisible && EmptyProjection(), "actual filename mode retires only owned denial and no search scope");
            Press(mode, "physical returns to denied Contents mode");
            WaitFor(() => vm.IsFileContentSearchMode && mode.IsChecked == true && vm.FileContentSearchQuery == "" &&
                ErrorState() && EmptyProjection() && Owns(denied.ThreadId), "new exact denied Contents visit restores current passive explanation before query");
            Require(Durable(), "filename mode and Contents reentry perform no archive, source or draft mutation");
            Console.WriteLine("Native Contents denial 118 guard mode: physical filename exit clears owned denial and empty Contents return repaints only current owner.");

            vm.SelectThreadCommand.Execute(vm.Threads.Single(row => row.ThreadId == eligible.ThreadId));
            WaitFor(() => Owns(eligible.ThreadId) && vm.CanSearchProjectContent && vm.IsFileContentSearchMode &&
                vm.FileContentSearchQuery == "" && field.Text == "" && AbsentError() && EmptyProjection(),
                "eligible blank actual owner clears denied status without an implicit request");
            Pump(420);
            Require(Owns(eligible.ThreadId) && AbsentError() && EmptyProjection() && Durable(),
                "blank eligible owner remains idle, no automatic scan or retired message after debounce");
            Enter(field, eligibleQuery);
            Require(vm.FileContentSearchQuery == eligibleQuery && work.GetValue(vm) is CancellationTokenSource &&
                scope.GetValue(vm) is not null && Owns(eligible.ThreadId),
                "actual physical eligible query admits its existing pending search work before owner switch");
            var pending = (CancellationTokenSource)work.GetValue(vm)!;
            vm.SelectThreadCommand.Execute(vm.Threads.Single(row => row.ThreadId == denied.ThreadId));
            WaitFor(() => Owns(denied.ThreadId) && !vm.CanSearchProjectContent && ErrorState() && EmptyProjection() &&
                vm.FileContentSearchQuery == "" && pending.IsCancellationRequested,
                "existing eligible work really cancels on denied-owner return; passive status has no new work");
            Pump(550);
            Require(ErrorState() && EmptyProjection() && Owns(denied.ThreadId) && Durable(),
                "retired eligible work cannot replace denial or mount stale results after cancellation");
            Console.WriteLine("Native Contents denial 118 guard retirement: eligible blank no implicit scan, physical admitted pending work cancels on denied owner and cannot publish stale result.");

            // A synchronous observer of denial retirement may deliberately
            // select a new eligible owner and set a newer query. The original
            // mode-exit continuation must not start a second search for it.
            var clearReentered = false;
            CancellationTokenSource? nestedWork = null;
            object? nestedScope = null;
            vm.PropertyChanged += (_, e) =>
            {
                if (clearReentered || e.PropertyName != nameof(vm.FileContentSearchStatus) ||
                    vm.FileContentSearchStatus != "" || vm.IsFileContentSearchMode || !Owns(denied.ThreadId)) return;
                clearReentered = true;
                vm.SelectThreadCommand.Execute(vm.Threads.Single(row => row.ThreadId == eligible.ThreadId));
                Require(Owns(eligible.ThreadId) && !vm.IsFileContentSearchMode,
                    "synchronous current owner changed while Contents mode was retired");
                vm.IsFileContentSearchMode = true;
                vm.FileContentSearchQuery = eligibleQuery;
                nestedWork = work.GetValue(vm) as CancellationTokenSource;
                nestedScope = scope.GetValue(vm);
                Require(nestedWork is not null && nestedScope is not null,
                    "synchronous newer explicit query owns its one existing eligible request");
            };
            // Assert on return from the actual physical MouseUp, before the
            // existing Pump100 can legitimately approach the 250ms debounce.
            Press(mode, "physical denied Contents exit triggers owner/query observer", () =>
                Require(clearReentered && nestedWork is not null && !nestedWork.IsCancellationRequested &&
                    ReferenceEquals(work.GetValue(vm), nestedWork) && nestedScope is not null &&
                    ReferenceEquals(scope.GetValue(vm), nestedScope) && Owns(eligible.ThreadId) &&
                    vm.FileContentSearchQuery == eligibleQuery,
                    "outer mode-exit cannot replace or duplicate the newer synchronous eligible work"));
            // After the unchanged pump, this exact scope and CTS may still be
            // pending or may already have legitimately settled its known result.
            // A replaced scope, other CTS, or cancellation is never accepted.
            Require(clearReentered && nestedWork is not null && !nestedWork.IsCancellationRequested &&
                nestedScope is not null && ReferenceEquals(scope.GetValue(vm), nestedScope) &&
                Owns(eligible.ThreadId) && vm.FileContentSearchQuery == eligibleQuery && field.Text == eligibleQuery &&
                (ReferenceEquals(work.GetValue(vm), nestedWork) || ExactSettledNestedResult()),
                "after original physical pump only the same pending work or its exact settled owned result is admitted");
            WaitFor(() => work.GetValue(vm) is null && vm.FileContentSearchResults.Count == 1 && ResultButtons().Length == 1 &&
                vm.FileContentSearchResults[0] is { RelativePath: fileName, LineNumber: 1 } && AbsentError() &&
                ReferenceEquals(scope.GetValue(vm), nestedScope) && ExactSettledNestedResult(),
                "only admitted newer eligible query settles its exact local mounted result");

            bool ExactSettledNestedResult()
            {
                var buttons = ResultButtons();
                return work.GetValue(vm) is null && nestedScope is not null &&
                    ReferenceEquals(scope.GetValue(vm), nestedScope) && vm.FileContentSearchResults.Count == 1 &&
                    vm.FileContentSearchResults[0] is { RelativePath: fileName, LineNumber: 1, DisplaySnippet: "a match" } match &&
                    match.Ranges.Count == 1 && match.Ranges[0].Start == 2 && match.Ranges[0].End == 7 &&
                    buttons.Length == 1 && ReferenceEquals(buttons[0].DataContext, match) && summary.IsEffectivelyVisible &&
                    AbsentError() && !vm.CanRetryStaleProjectContentSearch && Owns(eligible.ThreadId);
            }
            Require(Durable(), "synchronous retirement observer preserves original durable records/files and grants");
            ClearField(); WaitFor(() => EmptyProjection() && AbsentError(), "physical eligible clear retires its own search");
            vm.SelectThreadCommand.Execute(vm.Threads.Single(row => row.ThreadId == denied.ThreadId));
            WaitFor(() => Owns(denied.ThreadId) && ErrorState() && EmptyProjection(), "fresh denied owner after nested eligible work");
            Console.WriteLine("Native Contents denial 118 guard clear reentry: retired status observer's newer eligible work remains exact, outer mode-exit does not replace it.");

            // The new feedback setter itself may synchronously notify an owner
            // observer. Use the same existing canonical selection command, no
            // archive/grant change, to retire the exact source during publication.
            // Both diagnostic themes observed a stale unchecked binding after
            // the deliberate synthetic two-way reentry above. If that exact
            // mismatch exists, first physically align the checkbox with the
            // already-true VM (not a mode exit). The real exit still follows.
            if (mode.IsChecked == false && vm.IsFileContentSearchMode)
            {
                var receiptField = typeof(MainWindowViewModel).GetField("_archivedContentsDenial", hidden)
                    ?? throw new InvalidOperationException("Missing exact denial receipt.");
                var currentReceipt = receiptField.GetValue(vm);
                Require(currentReceipt is not null && mode.IsEffectivelyVisible && mode.IsEffectivelyEnabled &&
                    Owns(denied.ThreadId) && !vm.CanSearchProjectContent && ErrorState() && EmptyProjection() &&
                    vm.FileContentSearchQuery == "" && field.Text == "" && Durable(),
                    "only the measured unchecked widget/true VM mismatch on this exact idle denied owner may align");
                Press(mode, "physical aligns stale unchecked widget with already current Contents VM");
                Require(mode.IsChecked == true && vm.IsFileContentSearchMode && ReferenceEquals(receiptField.GetValue(vm), currentReceipt) &&
                    Owns(denied.ThreadId) && !vm.CanSearchProjectContent && ErrorState() && EmptyProjection() &&
                    vm.FileContentSearchQuery == "" && field.Text == "" && Durable(),
                    "alignment changes only widget check state, same denial receipt and no new work or scan");
            }
            Require(mode.IsChecked == true && vm.IsFileContentSearchMode && Owns(denied.ThreadId) && ErrorState() && EmptyProjection(),
                "actual checked current denied Contents preflight before physical mode exit");
            Press(mode, "physical leaves denied Contents before feedback reentry");
            WaitFor(() => !vm.IsFileContentSearchMode && AbsentError() && EmptyProjection(), "exact old denial retired before synchronous reentry");
            var reentered = false;
            vm.PropertyChanged += (_, e) =>
            {
                if (reentered || e.PropertyName != nameof(vm.FileContentSearchStatus) ||
                    vm.FileContentSearchStatus is not (messageEn or messageZh) || !Owns(denied.ThreadId)) return;
                reentered = true;
                vm.SelectThreadCommand.Execute(vm.Threads.Single(row => row.ThreadId == eligible.ThreadId));
            };
            Press(mode, "physical Contents reentry publishes new archived-owner feedback");
            WaitFor(() => reentered && Owns(eligible.ThreadId) && vm.CanSearchProjectContent && vm.IsFileContentSearchMode &&
                vm.FileContentSearchQuery == "" && AbsentError() && EmptyProjection(),
                "feedback observer selects exact eligible owner and old denial never resumes");
            Pump(420);
            Require(Owns(eligible.ThreadId) && AbsentError() && EmptyProjection() && Durable(),
                "synchronous owner retirement preserves eligible idle status and original durable state");
            vm.SelectThreadCommand.Execute(vm.Threads.Single(row => row.ThreadId == denied.ThreadId));
            WaitFor(() => Owns(denied.ThreadId) && ErrorState() && EmptyProjection() && vm.FileContentSearchQuery == "",
                "fresh exact archived owner after ABA gets only its current denial and no stale work");
            Require(Durable(), "actual owner ABA preserves archived flag, file, drafts, source, clipboard, and queue");
            Console.WriteLine("Native Contents denial 118 guard accepted: synchronous passive feedback owner retirement and fresh archived ABA, no implicit search or authority change.");

            void ClearField()
            {
                Press(field, "physical current Contents query clear");
                WaitFor(() => field.IsFocused && ReferenceEquals(main.FocusManager?.GetFocusedElement(), field),
                    "actual current Contents query owns keyboard focus before clear");
                main.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                main.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                main.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                main.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                WaitFor(() => field.Text == "" && vm.FileContentSearchQuery == "", "actual Ctrl+A/Backspace clears denied query exactly");
            }

            bool Owns(string id) => main.IsActive && ReferenceEquals(inspector.DataContext, vm) &&
                ReferenceEquals(main.DataContext, vm) && ReferenceEquals(vm.ActiveThread, vm.Threads.Single(row => row.ThreadId == id)) &&
                typeof(MainWindowViewModel).GetProperty("CurrentProject", hidden)!.GetValue(vm) is ProjectOption { IsRemote: false, IsArchived: false } p && p.Id == project &&
                vm.IsRightPanelOpen && vm.IsFilesTab && vm.IsFileTreeVisible && vm.ActiveInspectorFile is null &&
                vm.OpenFiles.Count == 0 && vm.Providers.Count == 0 && vm.SendPromptCommand.ExecutionTask is null;
            Button[] ResultButtons() => rows.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && button.Name == "FilesContentSearchResult").ToArray();
            bool EmptyProjection() => work.GetValue(vm) is null && scope.GetValue(vm) is null &&
                vm.FileContentSearchResults.Count == 0 && vm.FileContentSearchSummary == "" &&
                !summary.IsEffectivelyVisible && !vm.CanRetryStaleProjectContentSearch && ResultButtons().Length == 0;
            bool ErrorState() => status.IsEffectivelyVisible && status.Text == vm.FileContentSearchStatus &&
                status.Text is messageEn or messageZh;
            bool AbsentError() => status.Text == "" && vm.FileContentSearchStatus == "";
            bool Durable() => observer.ListThreads().Count == 2 &&
                Exact(observer.GetThread(eligible.ThreadId)) == eligibleRecord &&
                Exact(observer.GetThread(denied.ThreadId)) == archivedRecord &&
                observer.ReadComposerDraftWriteGuard(eligible.ThreadId) == savedEligibleDraft &&
                observer.ReadComposerDraftWriteGuard(denied.ThreadId) == savedArchivedDraft &&
                observer.ReadThreadUiStates().TryGetValue(denied.ThreadId, out var archive) && archive.IsArchived &&
                observer.ReadComposerQueue().Count == 0 && root.EnumerateFileSystemInfos().Count() == 1 &&
                File.ReadAllBytes(file).SequenceEqual(bytes) && File.GetLastWriteTimeUtc(file) == stamp &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel;
            void Enter(TextBox target, string text)
            {
                Press(target, "actual current native Contents query field");
                WaitFor(() => target.IsFocused && ReferenceEquals(main.FocusManager?.GetFocusedElement(), target),
                    "exact native Contents query field physically owns keyboard focus");
                main.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                main.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                main.KeyTextInput(text); Pump(80);
            }
            void Press(Control target, string reason, Action? immediatelyAfterMouseUp = null)
            {
                target.BringIntoView();
                Point? hit = null;
                WaitFor(() =>
                {
                    if (!target.IsEffectivelyVisible || !target.IsEffectivelyEnabled || target.Bounds.Width <= 0 ||
                        target.Bounds.Height <= 0 ||
                        target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), main) is not { } at ||
                        main.InputHitTest(at) is not Visual visual ||
                        !(ReferenceEquals(target, visual) || target.IsVisualAncestorOf(visual))) return false;
                    hit = at; return true;
                }, reason);
                var at = hit ?? throw new InvalidOperationException("Missing exact physical Contents target.");
                main.MouseMove(at); main.MouseDown(at, MouseButton.Left); main.MouseUp(at, MouseButton.Left);
                immediatelyAfterMouseUp?.Invoke(); Pump(100);
            }
        }
        finally
        {
            main.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
        static string Exact(ThreadRecord? record) => JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ThreadRecord);
    }
}
