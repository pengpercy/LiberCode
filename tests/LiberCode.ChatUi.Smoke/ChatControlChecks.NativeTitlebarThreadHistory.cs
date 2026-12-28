using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen SidebarChrome uses history.back/forward, not adjacent sidebar
    // rows. The native route slice here is ordinary local conversations only.
    internal static void NativeTitlebarThreadHistory()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("native-titlebar-thread-history-");
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            // An inert private checkout; all state is local SQLite fixtures.
            Environment.SetEnvironmentVariable("PATH", root.CreateSubdirectory("empty").FullName);
            var db = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var checkout = root.CreateSubdirectory("project").FullName;
            store.WriteSetting("project.location:fixture", checkout);
            var targetPath = Path.Combine(checkout, "guarded.txt");
            const string originalFile = "original local source";
            const string editedFile = "new exact guarded source";
            File.WriteAllText(targetPath, originalFile);
            var owners = new[] { "A", "B", "C", "D" }.Select(title =>
                store.CreateThread("fixture", "Fixture", title, Selection)).ToArray();
            var side = store.CreateLocalSideChat(owners[0].ThreadId, owners[0].ProjectId, "Side", Selection,
                owners[0].RuntimeMode, owners[0].InteractionMode)!;
            var ordered = owners.Append(side).ToArray();
            var drafts = ordered.ToDictionary(thread => thread.ThreadId, thread => "Unsent exact " + thread.Title);
            foreach (var (id, body) in drafts) store.WriteComposerDraft(id, body);
            store.WriteThreadUiStates(ordered.Select((thread, index) => new KeyValuePair<string, ThreadUiState>(
                thread.ThreadId, new(false, false, false, null, true, 10 + index * 10, null, null))));
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var vm = new MainWindowViewModel(store) { IsSidebarOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(vm.Threads.Select(thread => thread.ThreadId).SequenceEqual(ordered.Select(thread => thread.ThreadId)) &&
                vm.ActiveThread?.ThreadId == owners[0].ThreadId && side.LocalSideChatParentId == owners[0].ThreadId,
                "real startup has exact A/B/C/D/sidebar order, distinct local side, and A active");

            var window = new MainWindow { Width = 1440, Height = 950, DataContext = vm };
            window.Show();
            window.Activate();
            try
            {
                var input = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                // Linux right-caption chrome may move the sidebar toggle
                // out of this StackPanel; the two arrow controls remain here.
                var controls = window.FindControl<StackPanel>("LeadingToolbarControls")!.Children.OfType<Button>()
                    .Where(button => button.Name != "SidebarToggleButton").ToArray();
                Require(controls.Length == 2 && window.FindControl<Button>("SidebarToggleButton") is not null,
                    "the real titlebar has the two existing navigation arrows");
                var back = controls[0];
                var forward = controls[1];
                WaitFor(() => window.IsActive && Current(owners[0]) && back.IsEffectivelyVisible &&
                    forward.IsEffectivelyVisible && back.Bounds.Width > 0 && forward.Bounds.Width > 0,
                    "native titlebar and active editor have real mounted input");
                var initialDisabled = !back.IsEnabled && !forward.IsEnabled;
                Select(owners[2]);
                Select(owners[1]);
                Require(vm.Threads.IndexOf(vm.ActiveThread!) == 1 &&
                    vm.Threads[0].ThreadId == owners[0].ThreadId &&
                    owners[2].ThreadId != owners[0].ThreadId && back.IsEffectivelyEnabled && Unchanged(),
                    "real visits are A then C then B; old adjacent predecessor A differs from last visit C");
                var hadNoForward = !forward.IsEnabled;
                Console.WriteLine("Native titlebar history preflight: real A-C-B physical visits, adjacent A versus last-visited C, exact durable drafts.");
                ClickArrow(back);
                WaitFor(() => Current(owners[0]) || Current(owners[2]),
                    "the actual first Back click reached either the old adjacency or the exact previously visited route");
                if (Current(owners[0]) && Unchanged())
                    Console.WriteLine("Native titlebar history red: actual Back selects adjacent A instead of previously visited C, drafts unchanged.");
                Require(Current(owners[2]), "titlebar Back must select previously visited C rather than adjacent A");
                Require(initialDisabled && hadNoForward && back.IsEnabled && forward.IsEnabled,
                    "initial and newest boundaries disable arrows; middle visited route offers both");
                Console.WriteLine("Native titlebar history vector: actual Back follows nonadjacent visit C, not shelf order.");

                // An actual repeat of the same visible route is not another
                // history visit. Back and Forward keep their original cursor.
                Select(owners[2]);
                ClickArrow(back);
                WaitFor(() => Current(owners[0]) && !back.IsEnabled && forward.IsEnabled,
                    "same-route selection did not push, Back reaches A and disables at start");
                ClickDisabled(back);
                Require(Current(owners[0]), "disabled earliest Back cannot navigate");
                ClickArrow(forward);
                WaitFor(() => Current(owners[2]), "Forward returns to the exact C visit");
                ClickArrow(forward);
                WaitFor(() => Current(owners[1]) && !forward.IsEnabled,
                    "Forward reaches B and disables at newest visit");
                ClickDisabled(forward);
                Require(Current(owners[1]), "disabled newest Forward cannot navigate");
                ClickArrow(back);
                WaitFor(() => Current(owners[2]), "Back returns to C before branching");
                Select(owners[3]);
                Require(Current(owners[3]) && back.IsEnabled && !forward.IsEnabled && Unchanged(),
                    "fresh real D visit truncates old Forward B without changing durable drafts");
                ClickArrow(back);
                WaitFor(() => Current(owners[2]), "Back returns to C on the replacement branch");
                ClickArrow(forward);
                WaitFor(() => Current(owners[3]) && !forward.IsEnabled, "Forward now returns to D and not retired B");
                Console.WriteLine("Native titlebar history vector: duplicate visit ignored, boundaries disabled, fresh D retires former Forward B.");

                // D owns a real edited inspector file. A pending history
                // move to C must neither advance its cursor nor dispatch until
                // the shared guarded save completes. A newer actual sidebar
                // click to B supersedes that flight.
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("guarded.txt", targetPath, null, "", ""));
                WaitFor(() => vm.InspectorFileText.Contains(originalFile, StringComparison.Ordinal),
                    "existing exact local file is visible in native inspector");
                var edit = inspector.FindControl<Button>("EditInspectorText")!;
                Require(edit.IsEffectivelyVisible && edit.IsEffectivelyEnabled, "the real file offers native editing");
                Click(window, edit);
                var editor = inspector.FindControl<TextBox>("InspectorTextEditor")!;
                WaitFor(() => editor.IsEffectivelyVisible && editor.Text == originalFile,
                    "the mounted editor contains the exact private file");
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var writes = 0;
                var destinations = new List<string>();
                var lastObservedRoute = owners[3].ThreadId;
                Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> delayed = async (snapshot, text, token) =>
                {
                    Interlocked.Increment(ref writes);
                    await release.Task.WaitAsync(token);
                    return await WorkspaceTextEdit.SaveAsync(snapshot, text, token);
                };
                typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(vm, delayed);
                void WatchThread(object? _, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (args.PropertyName == nameof(vm.ActiveThread) && vm.ActiveThread is { } selected &&
                        selected.ThreadId != lastObservedRoute)
                    {
                        lastObservedRoute = selected.ThreadId;
                        destinations.Add(selected.ThreadId);
                        Require(File.ReadAllText(targetPath) == editedFile, "only the saved file may precede a route change");
                    }
                }
                vm.PropertyChanged += WatchThread;
                try
                {
                    Require(editor.Focus(), "actual local inspector editor owns the physical input");
                    var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(Key.A, primary, PhysicalKey.A, "a");
                    window.KeyRelease(Key.A, primary, PhysicalKey.A, "a");
                    Require(editor.SelectedText == originalFile, "actual select-all owns exact file content");
                    window.KeyTextInput(editedFile);
                    WaitFor(() => editor.Text == editedFile, "real native text input changes only the selected inspector draft");
                    Require(Volatile.Read(ref writes) == 0 && File.ReadAllText(targetPath) == originalFile,
                        "before actual Back there is an exact pending editor draft and no started save");
                    ClickArrow(back);
                    WaitFor(() => Volatile.Read(ref writes) == 1, "actual Back starts the guarded pending local file save");
                    Require(Current(owners[3]) && File.ReadAllText(targetPath) == originalFile &&
                        destinations.Count == 0 && back.IsEnabled && !forward.IsEnabled,
                        "history cursor and route do not advance while exact edited file write is held");
                    ClickRow(owners[1]);
                    Require(Current(owners[3]) && destinations.Count == 0,
                        "newer actual sidebar selection shares pending save without premature visit");
                    release.SetResult();
                    WaitFor(() => Current(owners[1]) && File.ReadAllText(targetPath) == editedFile,
                        "newer sidebar route commits only after shared real write");
                    Require(destinations.SequenceEqual(new[] { owners[1].ThreadId }) && Volatile.Read(ref writes) == 1 && !forward.IsEnabled,
                        "only latest route landed, old history intent was not counted");
                }
                finally
                {
                    vm.PropertyChanged -= WatchThread;
                    release.TrySetResult();
                }
                ClickArrow(back);
                WaitFor(() => Current(owners[3]), "Back now returns to D, proving losing C never consumed history");
                ClickArrow(forward);
                WaitFor(() => Current(owners[1]) && !forward.IsEnabled, "Forward returns to actual winning B visit");
                Console.WriteLine("Native titlebar history vector: real guarded file save held, only latest sidebar visit wins, losing Back does not mutate stack.");

                // Archive a visited, inactive fixture thread through the real
                // native archive operation. No global state or user file.
                vm.RemoveThreads([vm.Threads.Single(thread => thread.ThreadId == owners[3].ThreadId)], archive: true);
                WaitFor(() => observer.ReadThreadUiStates()[owners[3].ThreadId].IsArchived &&
                    Current(owners[1]) && !back.IsEnabled && !forward.IsEnabled,
                    "exact archived predecessor is unavailable; arrows cannot extrapolate another route");
                ClickDisabled(back);
                Require(Current(owners[1]) && Unchanged(), "archived predecessor cannot be reentered by disabled Back");
                ClickRow(side);
                WaitFor(() => vm.ActiveThread?.ThreadId == side.ThreadId && !back.IsEnabled && !forward.IsEnabled,
                    "actual owned side route is an unsupported history boundary");
                Require(observer.ReadComposerDraft(side.ThreadId) == drafts[side.ThreadId],
                    "the unsupported side visit does not change its stored draft");
                Select(owners[1]);
                Require(Current(owners[1]) && !back.IsEnabled && !forward.IsEnabled,
                    "ordinary fresh arrival after side context does not revive earlier local history");
                Console.WriteLine("Native titlebar history vector: archived destination refused and side route retires prior local visit history.");

                // Exercise the bounded structure through real user selection
                // commands; the main physical interaction vectors above do
                // not depend on private reflection or artificially seeded history.
                for (var i = 0; i < 65; i++)
                {
                    var target = owners[(i & 1) == 0 ? 0 : 1];
                    var row = vm.Threads.Single(thread => thread.ThreadId == target.ThreadId);
                    WaitFor(() => vm.SelectThreadCommand.CanExecute(row), "actual selection command is eligible for next visit");
                    vm.SelectThreadCommand.Execute(row);
                    WaitFor(() => Current(target), "actual local selection command completed during bounded history exercise");
                }
                Require(typeof(MainWindowViewModel).GetField("_threadVisitHistory", hidden)!.GetValue(vm) is
                    System.Collections.IList { Count: 64 } &&
                    typeof(MainWindowViewModel).GetField("_threadVisitIndex", hidden)!.GetValue(vm) is 63 &&
                    back.IsEnabled && !forward.IsEnabled && Unchanged(),
                    "65 actual selection commands retain exactly the latest 64 visits, no extra threads, sends or draft writes");
                // Synthetic duplicate projection controls, never durable
                // fixture data changes. Include otherwise ineligible copies so
                // filtering before identity admission cannot choose a winner.
                var historyField = typeof(MainWindowViewModel).GetField("_threadVisitHistory", hidden)!;
                var indexField = typeof(MainWindowViewModel).GetField("_threadVisitIndex", hidden)!;
                var navigate = typeof(MainWindowViewModel).GetMethod("NavigateThreadVisitAsync", hidden)!;
                var previous = vm.Threads.Single(thread => thread.ThreadId == owners[1].ThreadId);
                var current = vm.Threads.Single(thread => thread.ThreadId == owners[0].ThreadId);
                var duplicatePrevious = previous with { IsBorrowedWorktree = true };
                var duplicateCurrent = current with { IsBorrowedWorktree = true };
                foreach (var duplicate in new[] { duplicatePrevious, duplicateCurrent })
                {
                    vm.Threads.Add(duplicate);
                    try { RefusesAmbiguousVisit(); }
                    finally { vm.Threads.Remove(duplicate); }
                    Require(CanBack() && Current(owners[0]),
                        "removing the synthetic thread duplicate restores only the same admitted route");
                }
                var project = vm.Projects.Single(item => item.Id == owners[0].ProjectId);
                var duplicateProject = new ProjectOption(project.Id, "Synthetic ambiguous project", "Local",
                    root.CreateSubdirectory("ambiguous-project").FullName,
                    configuration: project.Configuration with { Archived = true });
                vm.Projects.Add(duplicateProject);
                try { RefusesAmbiguousVisit(); }
                finally { vm.Projects.Remove(duplicateProject); }
                Require(CanBack() && Current(owners[0]) && Unchanged(),
                    "removing the synthetic archived duplicate project restores the exact original local route");
                Console.WriteLine("Native titlebar history vector: duplicate source, destination and project projection all refuse exact navigation without changing history.");
                Console.WriteLine("Native titlebar history accepted: real visited routes, disabled boundaries, branch retirement, exact owner guards, bounded history and unchanged drafts.");

                bool CanBack() => typeof(MainWindowViewModel).GetProperty("CanNavigateThreadVisitBack")!.GetValue(vm) is true;

                void RefusesAmbiguousVisit()
                {
                    // Direct production gate invocation deliberately bypasses
                    // stale visual availability only; identity admission must
                    // still fail before the shared selection/save transaction.
                    Require(!CanBack(),
                        "ambiguous projected identity disables history admission");
                    var refused = (Task<bool>)navigate.Invoke(vm, [-1, (Func<bool>)(() => true)])!;
                    Require(refused.IsCompletedSuccessfully && !refused.Result &&
                        historyField.GetValue(vm) is System.Collections.IList { Count: 64 } &&
                        indexField.GetValue(vm) is 63 && Current(owners[0]) && Unchanged(),
                        "actual navigation gate rejects ambiguous owner before cursor or durable mutation");
                }

                bool Current(ThreadRecord thread) => vm.ActiveThread?.ThreadId == thread.ThreadId &&
                    vm.ComposerText == drafts[thread.ThreadId] && input.Text == drafts[thread.ThreadId] &&
                    input.IsEffectivelyVisible;
                bool Unchanged() => drafts.All(pair => observer.ReadComposerDraft(pair.Key) == pair.Value) &&
                    observer.ReadComposerQueue().Count == 0 && observer.ListThreads().Count == ordered.Length &&
                    observer.ListThreads().All(thread => thread.Turns.Count == 0) &&
                    observer.GetThread(side.ThreadId)?.LocalSideChatParentId == side.LocalSideChatParentId;
                void Select(ThreadRecord thread)
                {
                    ClickRow(thread);
                    WaitFor(() => Current(thread), "physical sidebar click adopts the exact known draft and route");
                }
                void ClickRow(ThreadRecord thread)
                {
                    Button? row = null;
                    WaitFor(() => (row = window.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                        button.DataContext is ThreadRow data && data.Thread.ThreadId == thread.ThreadId)) is not null,
                        "the exact native sidebar row is mounted");
                    var target = row!;
                    Require(window.InputHitTest(Center(target, window)) is Visual hit &&
                        (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit)),
                        "actual sidebar row owns its physical click");
                    Click(window, target);
                }
                void ClickArrow(Button button)
                {
                    Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                        window.InputHitTest(Center(button, window)) is Visual hit &&
                        (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                        "actual enabled titlebar arrow owns its physical click");
                    Click(window, button);
                }
                void ClickDisabled(Button button)
                {
                    Require(button.IsEffectivelyVisible && !button.IsEffectivelyEnabled,
                        "the native visible titlebar arrow is disabled at a valid boundary");
                    Click(window, button);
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
            Environment.SetEnvironmentVariable("PATH", oldPath);
            root.Delete(recursive: true);
        }
    }
}
