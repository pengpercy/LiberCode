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
    internal static void NativeFilesContentDenial118()
    {
        Require(OperatingSystem.IsLinux() && ProjectContentSearch.IsSupported,
            "existing bounded local native content-search helper must be available");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-local-content-denial118";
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
            Console.WriteLine("Native Contents denial 118 preflight: actual already archived local Files owner before typing and exact frozen query/options, no admitted search work or results.");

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
            Console.WriteLine("Native Contents denial 118 positive control: actual independently eligible local search mounts exact one result and no denial.");

            vm.SelectThreadCommand.Execute(vm.Threads.Single(row => row.ThreadId == denied.ThreadId));
            WaitFor(() => Owns(denied.ThreadId) && !vm.CanSearchProjectContent && vm.IsFileContentSearchMode &&
                field.IsEffectivelyVisible && vm.FileContentSearchQuery == "" && EmptyProjection(),
                "actual return to existing archived owner retires prior eligible content results/work/scope");
            Pump(350);
            Require(Owns(denied.ThreadId) && EmptyProjection() && Durable(),
                "no stale admitted result or automatic reopen survives return to the archived owner");
            var afterOwner = ErrorState();
            var emptyAfterOwner = AbsentError();
            Console.WriteLine($"Native Contents denial 118 observed: before={beforeTyping}, typed={afterTyping}, owner={afterOwner}; absent={emptyBeforeTyping}/{emptyAfterTyping}/{emptyAfterOwner}.");
            if (emptyBeforeTyping && emptyAfterTyping && emptyAfterOwner)
                Console.WriteLine("Native Contents denial 118 actual omission: exact ineligible local mounted Contents view silently lacks denial before typing, after query and after eligible owner retirement.");
            Require(beforeTyping && afterTyping && afterOwner,
                "native local Contents denial red: actual denied owner must visibly explain unavailability before query, during query and after old owner retirement");
            Console.WriteLine("Native Contents denial 118 accepted: actual ineligible local Contents status before/after typing and owner retirement, eligible exact result and immutable local state.");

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
            void Press(Control target, string reason)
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
                main.MouseMove(at); main.MouseDown(at, MouseButton.Left); main.MouseUp(at, MouseButton.Left); Pump(100);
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
