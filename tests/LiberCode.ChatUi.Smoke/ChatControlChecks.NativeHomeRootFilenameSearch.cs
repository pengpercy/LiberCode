using System.Reflection;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeHomeRootFilenameSearch()
    {
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string homeProject = "home-root-search-fixture";
        const string nestedProject = "home-nested-search-fixture";
        const string query = "stl";
        const string body = "solid part\n";
        const string draft = "Private synthetic unsent draft";
        const string warning = "无法搜索整个主目录，请选择其中的项目文件夹。";
        const string english = "Cannot search the entire home directory. Choose a project folder inside it.";
        var scratch = Directory.CreateTempSubdirectory("lc-home-filename-search-");
        var previousHome = Environment.GetEnvironmentVariable("HOME");
        try
        {
            var home = scratch.CreateSubdirectory("home");
            Environment.SetEnvironmentVariable("HOME", home.FullName);
            Require(Environment.GetEnvironmentVariable("HOME") == home.FullName &&
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify) == home.FullName,
                "the process home is the disposable fixture before any project or window is created");
            var checkout = home.CreateSubdirectory("OneDrive/Remix");
            var source = Path.Combine(checkout.FullName, "part.stl");
            File.WriteAllText(source, body);
            var outside = Path.Combine(scratch.FullName, "outside.stl");
            File.WriteAllText(outside, "outside synthetic home");
            var db = Path.Combine(scratch.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:" + homeProject, home.FullName);
            store.WriteSetting("project.location:" + nestedProject, checkout.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var homeThread = store.CreateThread(homeProject, "Fixture home", "Home root", Selection);
            var nestedThread = store.CreateThread(nestedProject, "Fixture nested", "Nested workspace", Selection);
            store.WriteComposerDraft(homeThread.ThreadId, draft);
            store.WriteComposerDraft(nestedThread.ThreadId, draft);
            var vm = new MainWindowViewModel(store) { ActiveThread = nestedThread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var delay = typeof(MainWindowViewModel).GetProperty("WaitForFilenameSearchAsync", hidden)!;
            var normalWait = (Func<TimeSpan, CancellationToken, Task>)delay.GetValue(vm)!;
            var schedules = 0;
            // Observe the real scheduler entry without changing its delay or the scanner.
            delay.SetValue(vm, (Func<TimeSpan, CancellationToken, Task>)((duration, token) =>
            {
                Interlocked.Increment(ref schedules);
                return normalWait(duration, token);
            }));
            var pending = typeof(MainWindowViewModel).GetField("_pendingFilenameScan", hidden)!;
            var root = typeof(MainWindowViewModel).GetProperty("InspectorViewportCheckout", hidden)!;
            var window = new MainWindow { Width = 1320, Height = 850, DataContext = vm };
            window.Show();
            window.Activate();
            try
            {
                vm.SelectInspectorTabCommand.Execute("Files");
                var panel = window.FindControl<RightPanelTabs>("Inspector")!;
                var field = panel.FindControl<TextBox>("FileTreeSearchField")!;
                var status = panel.FindControl<TextBlock>("FileTreeSearchStatusLabel")!;
                var retry = panel.FindControl<Button>("FileTreeSearchRetryButton")!;
                WaitFor(() => OnProject(nestedProject, nestedThread.ThreadId) && field.IsEffectivelyVisible &&
                    RootMounted(source) && (field.IsFocused || field.Focus()),
                    "the registered nested workspace has its actual root file and focused Files query");
                Search(query);
                WaitFor(() => pending.GetValue(vm) is null && ExactHit("part.stl"),
                    "physical filename query returns the exact local file inside the registered nested workspace");
                Require(schedules > 0 && vm.FileTreeSearchStatus.Length == 0 && vm.ActiveInspectorFile is null,
                    "ordinary local lookup exercised the actual scheduled scanner without opening a file");
                Clear();
                vm.ActiveThread = homeThread;
                WaitFor(() => OnProject(homeProject, homeThread.ThreadId) && field.IsEffectivelyVisible &&
                    RootMounted(Path.Combine(home.FullName, "OneDrive")) && (field.IsFocused || field.Focus()),
                    "the separately registered disposable home has its ordinary collapsed root listing, not a search");
                var before = Volatile.Read(ref schedules);
                Console.WriteLine("Native home filename preflight: isolated HOME, mounted nested result and separately registered ordinary home root.");
                Search(query);
                WaitFor(() => pending.GetValue(vm) is null &&
                    (ExactHit("OneDrive/Remix/part.stl") || Refused()),
                    "home-root lookup completes with the known legacy hit or explicit policy refusal");
                if (ExactHit("OneDrive/Remix/part.stl") && Volatile.Read(ref schedules) > before)
                    Console.WriteLine("Native home filename old outcome: actual recursive query exposed the disposable HOME descendant.");
                Require(Refused() && Volatile.Read(ref schedules) == before &&
                    vm.VisibleFileTreeNodes.Count == 0 && ResultButtons().Length == 0 &&
                    vm.ActiveInspectorFile is null && !vm.IsFileViewerVisible && field.IsFocused,
                    "Native home filename red: exact home root must refuse before scheduling the recursive filename scan.");
                // Changing a real query option or issuing a second query cannot resurrect a refused search.
                vm.IncludeAncestorFilePathMatches = !vm.IncludeAncestorFilePathMatches;
                Search("part");
                WaitFor(Refused, "the same home root refuses a second physical query and changed match option");
                Require(Volatile.Read(ref schedules) == before && pending.GetValue(vm) is null &&
                    vm.VisibleFileTreeNodes.Count == 0 && ResultButtons().Length == 0,
                    "home refusal did not schedule either variation");
                Clear();
                WaitFor(() => RootMounted(Path.Combine(home.FullName, "OneDrive")) && !status.IsEffectivelyVisible,
                    "clearing the denied query returns to ordinary non-search home browsing");
                var ordinaryHomePath = Path.Combine(home.FullName, "OneDrive");
                var retainedHomeRow = vm.VisibleFileTreeNodes.Single(node => !node.IsNameSearchResult &&
                    node.FullPath == ordinaryHomePath);
                vm.SelectFileTreeNode(retainedHomeRow);
                var staleWarning = false;
                var retirementSchedules = Volatile.Read(ref schedules);
                var retirementSelection = typeof(MainWindowViewModel).GetField("_selectedFileTreeNode", hidden)!;
                PropertyChangedEventHandler retiredStatus = (_, change) =>
                {
                    if (change.PropertyName == nameof(MainWindowViewModel.FileTreeSearchStatus) &&
                        vm.FileTreeSearchStatus is warning or english) staleWarning = true;
                };
                vm.PropertyChanged += retiredStatus;
                try
                {
                    // No dispatcher pump between these public query changes.
                    // The obsolete posted refusal must not clear a reused
                    // ordinary row or leave its flag detached from its owner.
                    vm.FileTreeSearchQuery = query;
                    Require(pending.GetValue(vm) is null && Volatile.Read(ref schedules) == retirementSchedules,
                        "the exact home policy retires pending scans immediately before publication");
                    vm.FileTreeSearchQuery = "";
                    Pump(120);
                    WaitFor(() => RootMounted(ordinaryHomePath) && vm.FileTreeSearchQuery == "" &&
                        !status.IsEffectivelyVisible && pending.GetValue(vm) is null,
                        "rapid query-clear preserves the ordinary root after the old policy callback");
                    Require(!staleWarning && retainedHomeRow.IsSelected &&
                        ReferenceEquals(retirementSelection.GetValue(vm), retainedHomeRow) &&
                        vm.VisibleFileTreeNodes.Contains(retainedHomeRow) && Volatile.Read(ref schedules) == retirementSchedules,
                        "retired refusal cannot clear or ghost a restored same-row selection");
                    // Queue a second stale refusal, leave and return to the
                    // exact same registered HOME before the dispatcher runs.
                    vm.FileTreeSearchQuery = query;
                    vm.ActiveThread = nestedThread;
                    vm.ActiveThread = homeThread;
                    Pump(120);
                    WaitFor(() => OnProject(homeProject, homeThread.ThreadId) && RootMounted(ordinaryHomePath) &&
                        vm.FileTreeSearchQuery == "" && !status.IsEffectivelyVisible && pending.GetValue(vm) is null,
                        "actual HOME-to-nested-to-HOME ownership ABA returns to ordinary browsing");
                    Require(!staleWarning && Volatile.Read(ref schedules) == retirementSchedules &&
                        vm.VisibleFileTreeNodes.All(node => !node.IsNameSearchResult),
                        "the old home policy cannot publish into a newer equal home owner or schedule a scan");
                    Console.WriteLine("Native home filename retired policy: rapid clear preserves exact restored selection; actual HOME owner ABA cannot publish.");
                }
                finally { vm.PropertyChanged -= retiredStatus; }
                // The filename query is passive display state, not a
                // keyboard lease. Closing the pane before the posted policy
                // runs must not lose the refusal or create a new scan.
                var hiddenSchedules = Volatile.Read(ref schedules);
                vm.FileTreeSearchQuery = query;
                vm.IsRightPanelOpen = false;
                WaitFor(() => !vm.IsRightPanelOpen && !field.IsEffectivelyVisible &&
                    vm.FileTreeSearchStatus is warning or english && vm.VisibleFileTreeNodes.Count == 0 &&
                    vm.FileTreeSearchQuery == query && pending.GetValue(vm) is null,
                    "the same passive HOME query publishes refusal while the actual pane is hidden");
                Require(Volatile.Read(ref schedules) == hiddenSchedules,
                    "closing the pane before policy publication did not schedule a filename scan");
                vm.IsRightPanelOpen = true;
                WaitFor(() => vm.IsRightPanelOpen && field.IsEffectivelyVisible && Refused() &&
                    vm.FileTreeSearchQuery == query && ResultButtons().Length == 0,
                    "actual pane reopening retains the same passive HOME refusal");
                Require(Volatile.Read(ref schedules) == hiddenSchedules && pending.GetValue(vm) is null,
                    "reopening the exact passive HOME refusal does not schedule a filename scan");
                Console.WriteLine("Native home filename hidden policy: actual pane hide and reopen retains same query refusal without scheduling.");
                Clear();
                WaitFor(() => RootMounted(ordinaryHomePath) && !status.IsEffectivelyVisible,
                    "clearing the reopened refusal returns ordinary home browsing before physical reentry");
                var homeRow = vm.VisibleFileTreeNodes.Single(node => !node.IsNameSearchResult &&
                    node.FullPath == ordinaryHomePath);
                vm.SelectFileTreeNode(homeRow);
                Require(homeRow.IsSelected && RootMounted(homeRow.FullPath),
                    "the exact ordinary mounted home row is selected before the next search");
                var changedOwner = false;
                var leakedStatus = false;
                var selectionField = typeof(MainWindowViewModel).GetField("_selectedFileTreeNode", hidden);
                var currentProjectProperty = typeof(MainWindowViewModel).GetProperty("CurrentProject", hidden);
                void TraceReentry(string stage)
                {
                    var project = currentProjectProperty?.GetValue(vm) as ProjectOption;
                    var scope = root.GetValue(vm) as string;
                    var scopeName = scope == home.FullName ? "home" : scope == checkout.FullName ? "nested" : "other";
                    var modelRows = string.Join(",", vm.VisibleFileTreeNodes.Select(row => $"{row.RelativePath}:{row.IsNameSearchResult}"));
                    var mountedRows = string.Join(",", ResultButtons().Select(button => (button.DataContext as FileTreeNode)?.RelativePath));
                    Console.WriteLine($"Native home filename reentry diagnostic {stage}: callback={changedOwner}; priorSelected={homeRow.IsSelected}; priorReference={ReferenceEquals(selectionField?.GetValue(vm), homeRow)}; threadHome={vm.ActiveThread?.ThreadId == homeThread.ThreadId}; threadNested={vm.ActiveThread?.ThreadId == nestedThread.ThreadId}; projectHome={project?.Id == homeProject}; projectNested={project?.Id == nestedProject}; scope={scopeName}; query={vm.FileTreeSearchQuery}; field={field.Text}; pending={pending.GetValue(vm) is not null}; schedules={Volatile.Read(ref schedules)}; status={vm.FileTreeSearchStatus}; activeWindow={window.IsActive}; visible={vm.IsFileTreeVisible}; focus={field.IsFocused}; modelRows={modelRows}; mountedRows={mountedRows}; leaked={leakedStatus}");
                }
                PropertyChangedEventHandler selectObserver = (_, change) =>
                {
                    if (changedOwner || change.PropertyName != nameof(FileTreeNode.IsSelected) || homeRow.IsSelected) return;
                    changedOwner = true;
                    TraceReentry("callback-entry");
                    // This actual synchronous selection notification can move
                    // the owner before the outer refusal finishes publishing.
                    vm.ActiveThread = nestedThread;
                    TraceReentry("callback-after-switch");
                    vm.FileTreeSearchQuery = "part";
                    TraceReentry("callback-after-query");
                };
                PropertyChangedEventHandler statusObserver = (_, change) =>
                {
                    if (changedOwner && change.PropertyName == nameof(MainWindowViewModel.FileTreeSearchStatus) &&
                        vm.ActiveThread?.ThreadId == nestedThread.ThreadId &&
                        vm.FileTreeSearchStatus is warning or english) leakedStatus = true;
                };
                homeRow.PropertyChanged += selectObserver;
                vm.PropertyChanged += statusObserver;
                try
                {
                    Require(field.IsFocused || field.Focus(), "the real home field owns the reentrant physical query");
                    TraceReentry("before-physical-key");
                    window.KeyTextInput(query);
                    TraceReentry("after-physical-key");
                    try
                    {
                        WaitFor(() => changedOwner && OnProject(nestedProject, nestedThread.ThreadId) &&
                            vm.FileTreeSearchQuery == "part" && pending.GetValue(vm) is null && ExactHit("part.stl"),
                            "the synchronous deselection observer moves to the nested workspace and its actual newer query finishes");
                    }
                    catch (InvalidOperationException)
                    {
                        TraceReentry("timeout");
                        throw;
                    }
                    TraceReentry("new-owner-settled");
                    Require(!leakedStatus && vm.FileTreeSearchStatus.Length == 0,
                        "the retired home refusal cannot overwrite the newer nested query status");
                    Console.WriteLine("Native home filename reentrancy: actual old home selection callback switches owner; newer nested search survives.");
                }
                finally
                {
                    homeRow.PropertyChanged -= selectObserver;
                    vm.PropertyChanged -= statusObserver;
                }
                using var peer = new SqliteOrchestrationEngine(db);
                Require(Volatile.Read(ref schedules) > before && !status.IsEffectivelyVisible &&
                    vm.ActiveInspectorFile is null && peer.ReadComposerDraft(homeThread.ThreadId) == draft &&
                    peer.ReadComposerDraft(nestedThread.ThreadId) == draft && peer.ReadComposerQueue().Count == 0 &&
                    peer.GetThread(homeThread.ThreadId)!.Turns.Count == 0 && peer.GetThread(nestedThread.ThreadId)!.Turns.Count == 0 &&
                    File.ReadAllText(source) == body && File.ReadAllText(outside) == "outside synthetic home",
                    "the refusal and nested control never change file bytes, durable drafts or submission queue");
                Console.WriteLine("Native home filename accepted: no scheduled home scan, visible policy refusal, clear and nested registered project remain usable.");

                bool OnProject(string project, string thread) => window.IsActive &&
                    vm.ActiveThread is { } active && active.ThreadId == thread && active.ProjectId == project &&
                    Equals(root.GetValue(vm), project == homeProject ? home.FullName : checkout.FullName) && vm.IsFileTreeVisible;
                bool RootMounted(string path) => vm.VisibleFileTreeNodes.Any(node => !node.IsNameSearchResult && node.FullPath == path) &&
                    panel.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                        button.DataContext is FileTreeNode { IsNameSearchResult: false } node && node.FullPath == path);
                Button[] ResultButtons() => panel.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.IsEffectivelyVisible && button.DataContext is FileTreeNode { IsNameSearchResult: true, IsDirectory: false }).ToArray();
                bool ExactHit(string relative) => vm.VisibleFileTreeNodes.Where(node => node.IsNameSearchResult && !node.IsDirectory)
                    .Select(node => node.RelativePath).SequenceEqual([relative]) &&
                    ResultButtons().Length == 1 && ResultButtons()[0].DataContext is FileTreeNode node && node.FullPath == source;
                bool Refused() => vm.FileTreeSearchStatus is warning or english && status.IsEffectivelyVisible &&
                    status.Text == vm.FileTreeSearchStatus && !retry.IsEffectivelyVisible && !vm.FileTreeSearchFailed;
                void Search(string text)
                {
                    Require(field.IsFocused || field.Focus(), "the actual Files query owns physical input");
                    field.SelectAll();
                    window.KeyTextInput(text);
                    WaitFor(() => field.Text == text && vm.FileTreeSearchQuery == text, "physical query reached the actual bound field");
                }
                void Clear()
                {
                    Require(field.IsFocused || field.Focus(), "the filename field retains its physical clear route");
                    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    WaitFor(() => string.IsNullOrEmpty(field.Text) && vm.FileTreeSearchQuery == "" && pending.GetValue(vm) is null,
                        "Escape clears the actual query and retires its generation");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", previousHome);
            scratch.Delete(recursive: true);
        }
    }
}
