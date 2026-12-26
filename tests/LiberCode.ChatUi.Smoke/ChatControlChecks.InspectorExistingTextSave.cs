using System.Reflection;
using System.Text;
using Avalonia.Automation;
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
    internal static void InspectorExistingTextSave(bool autosave = false, bool close = false, bool closeTab = false, bool readonlyRetry = false, bool cancelAfterAutosave = false, bool closeInFlight = false, bool backFlush = false, bool switchFlush = false, bool rejoinCompletedSave = false, bool tabFlush = false, bool hideFlush = false, bool rejoinQueuedSave = false, bool typeWhileSaving = false, bool threadNavigationFlush = false, bool sidebarNavigation = false, bool sidebarConflict = false, bool sidebarReselect = false, bool paletteNavigation = false, bool pendingStatus = false, bool pendingFailure = false, bool dismissSaveError = false, bool closeWithNeighbor = false, bool pendingRejoinDraft = false, bool pendingRejoinConflict = false, bool pendingRejoinExternalReload = false)
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-inspector-save-");
        SqliteOrchestrationEngine? engine = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            engine = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "test.db"));
            var root = fixture.CreateSubdirectory("checkout").FullName;
            const string project = "save-fixture";
            engine.WriteSetting($"project.location:{project}", root);
            var thread = engine.CreateThread(project, "Fixture", "Save an existing file", Selection);
            var firstDestination = sidebarNavigation ? engine.CreateThread(project, "Fixture", "First destination", Selection) : null;
            var latestDestination = sidebarNavigation ? engine.CreateThread(project, "Fixture", "Latest destination", Selection) : null;
            var target = Path.Combine(root, cancelAfterAutosave ? "README.md" : " plan.txt");
            var neighbor = Path.Combine(root, "plan.txt");
            var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
            File.WriteAllText(target, "旧内容\n", utf8Bom);
            File.WriteAllText(neighbor, "untouched");

            var vm = new MainWindowViewModel(engine) { ActiveThread = thread };
            workspace = vm;
            RightPanelTabs inspector;
            if (tabFlush || hideFlush || sidebarNavigation)
            {
                var main = new MainWindow { Width = 1180, Height = 690, DataContext = vm };
                window = main;
                inspector = main.FindControl<RightPanelTabs>("Inspector")!;
                if (tabFlush) vm.SelectInspectorTabCommand.Execute("Diff");
            }
            else
            {
                inspector = new RightPanelTabs { DataContext = vm };
                window = new Window { Width = 810, Height = 585, DataContext = vm, Content = inspector };
            }
            window.Show();
            InlineFileReference? keptNeighbor = null;
            if (closeWithNeighbor)
            {
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(neighbor), neighbor, null, "", ""));
                Await(() => vm.ActiveInspectorFile?.FullPath == neighbor &&
                    vm.InspectorFileText.Contains("untouched", StringComparison.Ordinal),
                    "the real kept neighbor is mounted before opening the edit target");
                keptNeighbor = vm.OpenFiles.Single(file => file.FullPath == neighbor);
            }
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(target), target, null, "", ""));
            Await(() => vm.InspectorFileText.Contains("旧内容", StringComparison.Ordinal), "existing text is visible in the real file preview");
            var edit = inspector.FindControl<Button>("EditInspectorText");
            Require(edit is { IsEffectivelyVisible: true, IsEnabled: true }, "an existing local text file offers native editing");
            Click(window, edit!);
            var editor = inspector.FindControl<TextBox>("InspectorTextEditor");
            var save = inspector.FindControl<Button>("SaveInspectorText");
            Await(() => editor is { IsEffectivelyVisible: true } && save is { IsEffectivelyVisible: true }, "native edit and save controls are present");
            Require(editor!.Text == "旧内容\n", "editor opens exact source text without preview decorations");

            if (dismissSaveError)
            {
                var dismissFeedback = inspector.FindControl<TextBlock>("InspectorTextSaveStatus")!;
                var writes = new List<string>();
                var notifications = 0;
                Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer =
                    (_, contents, _) =>
                    {
                        writes.Add(contents);
                        return Task.FromResult(WorkspaceTextSaveOutcome.Unavailable);
                    };
                typeof(MainWindowViewModel).GetField("_writeInspectorText", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(vm, writer);
                static bool IsFailure(string? value) => value?.Contains("Could not save", StringComparison.Ordinal) == true ||
                    value?.Contains("无法保存", StringComparison.Ordinal) == true;
                void Watch(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (args.PropertyName == nameof(vm.InspectorTextSaveStatus) && IsFailure(vm.InspectorTextSaveStatus))
                        notifications++;
                }
                vm.PropertyChanged += Watch;
                try
                {
                    editor.Text = "a";
                    Await(() => writes.Count == 1 && !vm.IsSavingInspectorText && IsFailure(dismissFeedback.Text),
                        "the first file write fails in the real editor");
                    var dismiss = inspector.FindControl<Button>("DismissInspectorTextSaveFailure");
                    Require(dismiss is { IsEffectivelyVisible: true, IsEnabled: true } && notifications == 1,
                        "The current file displays a dismissible save failure.");
                    editor.Text = "ab";
                    Await(() => writes.Count == 2 && !vm.IsSavingInspectorText,
                        "new edits still attempt another save behind the same visible failure");
                    Require(dismiss!.IsEffectivelyVisible && IsFailure(dismissFeedback.Text) && notifications == 1,
                        "Another failure keeps the existing notice without announcing it again.");
                    Click(window, dismiss!, settleMs: 0);
                    Await(() => !dismiss!.IsEffectivelyVisible && !IsFailure(dismissFeedback.Text), "dismissing the current failure hides just the notice");
                    Require(dismissFeedback.IsEffectivelyVisible && writes.Count == 2 && editor.Text == "ab" &&
                        editor.IsEffectivelyVisible && File.ReadAllText(target) == "旧内容\n",
                        "dismissing an error keeps the draft pending and never attempts a write");
                    editor.Text = "abc";
                    Await(() => writes.Count == 3 && !vm.IsSavingInspectorText && IsFailure(dismissFeedback.Text) && dismiss!.IsEffectivelyVisible,
                        "the next failed write can report a new error after dismissal");
                    Require(notifications == 2 && writes.SequenceEqual(new[] { "a", "ab", "abc" }) &&
                        editor.Text == "abc" && File.ReadAllText(target) == "旧内容\n",
                        "re-reporting the failure never changes the file or retires the latest draft");
                }
                finally { vm.PropertyChanged -= Watch; }
                return;
            }

            if (pendingStatus)
            {
                const string original = "旧内容\n";
                const string first = "first autosave revision";
                const string latest = "latest autosave revision";
                var pendingFeedback = inspector.FindControl<TextBlock>("InspectorTextSaveStatus")!;
                var firstRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var latestRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var submissions = new List<string>();
                var prematureConfirmation = false;
                var hiddenBeforeLatest = false;
                Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = Write;
                typeof(MainWindowViewModel).GetField("_writeInspectorText", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(vm, writer);
                bool Saved(string? text) => text is "Saved." or "已保存。";
                bool Failed(string? text) => text?.Contains("Could not save", StringComparison.Ordinal) == true ||
                    text?.Contains("无法保存", StringComparison.Ordinal) == true;

                void Observe(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (args.PropertyName != nameof(vm.InspectorTextSaveStatus) ||
                        File.ReadAllText(target) == latest) return;
                    prematureConfirmation |= Saved(vm.InspectorTextSaveStatus);
                    hiddenBeforeLatest |= string.IsNullOrWhiteSpace(vm.InspectorTextSaveStatus);
                }

                vm.PropertyChanged += Observe;
                try
                {
                    editor.Text = pendingFailure ? latest : first;
                    Await(() => submissions.Count == 1, "the first autosave reaches the controlled writer");
                    if (!pendingFailure)
                    {
                        editor.Text = latest;
                        Pump(30);
                        firstRelease.SetResult();
                        Await(() => submissions.Count == 2, "the queued revision reaches the second write");
                        Require(submissions.SequenceEqual(new[] { first, latest }) && File.ReadAllText(target) == first &&
                            editor.Text == latest, "the first revision really reached disk while the latest is still pending");
                        Require(!hiddenBeforeLatest && !prematureConfirmation &&
                            pendingFeedback.IsEffectivelyVisible && !Saved(pendingFeedback.Text),
                            "Pending feedback stays visible without claiming saved until the latest revision commits.");
                    }
                    latestRelease.SetResult();
                    if (pendingFailure)
                    {
                        Await(() => !vm.IsSavingInspectorText && Failed(pendingFeedback.Text), "the newest write's failure is visible");
                        Require(pendingFeedback.IsEffectivelyVisible && (pendingFeedback.Text?.Contains("still pending", StringComparison.Ordinal) == true ||
                            pendingFeedback.Text?.Contains("仍待保存", StringComparison.Ordinal) == true) &&
                            editor.IsEffectivelyVisible && editor.Text == latest && File.ReadAllText(target) == original &&
                            submissions.SequenceEqual(new[] { latest }) && !prematureConfirmation,
                            "A failed latest write explicitly remains pending and preserves the unchanged disk and draft.");
                    }
                    else
                    {
                        Await(() => !vm.IsSavingInspectorText && Saved(pendingFeedback.Text), "saved is finally visible after the newest write");
                        Require(File.ReadAllText(target) == latest && editor.IsEffectivelyVisible && !prematureConfirmation,
                            "the saved message confirms the newest revision actually reached disk");
                    }
                }
                finally
                {
                    vm.PropertyChanged -= Observe;
                    firstRelease.TrySetResult();
                    latestRelease.TrySetResult();
                }
                return;

                async Task<WorkspaceTextSaveOutcome> Write(WorkspaceTextSnapshot snapshot, string content, CancellationToken token)
                {
                    submissions.Add(content);
                    if (content == first) await firstRelease.Task.WaitAsync(token);
                    else await latestRelease.Task.WaitAsync(token);
                    return pendingFailure ? WorkspaceTextSaveOutcome.Unavailable :
                        await WorkspaceTextEdit.SaveAsync(snapshot, content, token);
                }
            }

            if (hideFlush)
            {
                const string pending = "flush before closing the inspector";
                editor.Text = pending;
                var hidden = false;
                var savedWhenHidden = false;
                void WatchPanel(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (e.PropertyName != nameof(vm.IsRightPanelOpen) || vm.IsRightPanelOpen || hidden) return;
                    hidden = true;
                    savedWhenHidden = File.ReadAllText(target) == pending;
                }
                vm.PropertyChanged += WatchPanel;
                try
                {
                    var closeInspector = window.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && AutomationProperties.GetName(button) is "关闭右侧检查器" or "Close right sidebar");
                    Click(window, closeInspector, settleMs: 0);
                    Await(() => hidden, "the actual close-inspector button hides the panel");
                }
                finally { vm.PropertyChanged -= WatchPanel; }
                Require(savedWhenHidden && !vm.IsInspectorTextEditing,
                    "closing the inspector saves the pending edit before its editor disappears");
                Require(File.ReadAllText(neighbor) == "untouched", "closing the inspector changes no adjacent record");
                return;
            }

            if (tabFlush)
            {
                const string pending = "flush before switching inspector surfaces";
                editor.Text = pending;
                var switched = false;
                var savedAtSwitch = false;
                void WatchTab(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (e.PropertyName != nameof(vm.ActiveRightPanelTab) || !vm.IsDiffTab || switched) return;
                    switched = true;
                    savedAtSwitch = File.ReadAllText(target) == pending;
                }
                vm.PropertyChanged += WatchTab;
                try
                {
                    var tab = window.GetVisualDescendants().OfType<Border>().Single(candidate =>
                        candidate.IsEffectivelyVisible && candidate.Classes.Contains("inspectorTabChip") &&
                        candidate.DataContext is InspectorTab { Id: "Diff" });
                    var point = Center(tab, window);
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                    Await(() => switched, "clicking the real Diff chip switches the native inspector surface");
                }
                finally { vm.PropertyChanged -= WatchTab; }
                Require(savedAtSwitch, "clicking another inspector tab writes the pending draft before hiding Files");
                Require(File.ReadAllText(neighbor) == "untouched", "switching tabs never changes the adjacent file");
                Require(vm.IsDiffTab && engine.ReadSetting("palette.thread-picks.v1") is null,
                    "a local inspector tab change is not a palette open");
                return;
            }

            if (sidebarNavigation)
            {
                const string draft = "sidebar draft waiting for disk";
                const string external = "newer external contents";
                const string original = "旧内容\n";
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var writes = 0;
                Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = DelayedSave;
                typeof(MainWindowViewModel).GetField("_writeInspectorText", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(vm, writer);

                var destinations = new List<string>();
                void WatchThread(object? _, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (args.PropertyName == nameof(vm.ActiveThread) && vm.ActiveThread is { } selected)
                    {
                        destinations.Add(selected.ThreadId);
                        Require(File.ReadAllText(target) == draft, "the sidebar must only switch after the save lands on disk");
                    }
                }
                Button Row(string id) => window.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
                vm.PropertyChanged += WatchThread;
                try
                {
                    editor.Text = draft;
                    Select(firstDestination!);
                    Await(() => writes > 0, "first sidebar click triggers a guarded file save");
                    Require(vm.ActiveThread?.ThreadId == thread.ThreadId && File.ReadAllText(target) == original,
                        "selection stays in the old conversation until the file write finishes");
                    Select(sidebarReselect ? thread : latestDestination!);
                    if (paletteNavigation)
                        Require(engine.ReadSetting("palette.thread-picks.v1") is null &&
                            vm.ActiveThread?.ThreadId == thread.ThreadId && editor.IsEffectivelyVisible,
                            "neither pending palette selection can record an open before the guarded save");
                    if (sidebarConflict) File.WriteAllText(target, external, utf8Bom);
                    release.SetResult();

                    if (sidebarConflict)
                    {
                        Await(() => vm.InspectorTextSaveStatus.Contains("未覆盖", StringComparison.Ordinal) ||
                            vm.InspectorTextSaveStatus.Contains("not overwritten", StringComparison.Ordinal),
                            "the sidebar shows a real external-write conflict");
                        Pump(100);
                        Require(destinations.Count == 0 && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                            editor.IsEffectivelyVisible && editor.Text == draft && File.ReadAllText(target) == external &&
                            writes == 1, "one conflict blocks both clicks while preserving the visible draft and external file");
                    }
                    else if (sidebarReselect)
                    {
                        Await(() => File.ReadAllText(target) == draft && !vm.IsSavingInspectorText,
                            "the interrupted navigation still completes its save");
                        Pump(100);
                        Require(destinations.Count == 0 && vm.ActiveThread?.ThreadId == thread.ThreadId && writes == 1,
                            "clicking the original conversation cancels the earlier destination without losing the file edit");
                    }
                    else
                    {
                        Await(() => destinations.Count > 0, "a queued sidebar destination becomes active");
                        Require(destinations.SequenceEqual(new[] { latestDestination!.ThreadId }) && writes == 1,
                            "only the most recent sidebar click wins, with a single file write");
                        if (paletteNavigation)
                        {
                            Await(() => engine.ReadSetting("palette.thread-picks.v1") is not null,
                                "only a committed destination may persist a palette open");
                            var saved = engine.ReadPaletteThreadPicks(DateTimeOffset.UtcNow);
                            Require(saved.Count == 1 && saved[0].ThreadId == latestDestination!.ThreadId &&
                                saved[0].Query == "LATEST DESTINATION" && saved[0].Score == 1 &&
                                saved[0].ScoredAt is null && File.ReadAllText(neighbor) == "untouched",
                                "the losing request creates neither a pick nor an extra counted open");
                            Console.WriteLine("Palette open history: pending edits saved once, only latest owner recorded.");
                        }
                    }
                }
                finally
                {
                    vm.PropertyChanged -= WatchThread;
                    release.TrySetResult();
                }
                return;

                void Select(ThreadRecord destination)
                {
                    if (!paletteNavigation)
                    {
                        Click(window, Row(destination.ThreadId), settleMs: 0);
                        return;
                    }

                    vm.OpenCommandPaletteCommand.Execute(null);
                    var paletteField = typeof(MainWindow).GetField("_commandPalette",
                        BindingFlags.Instance | BindingFlags.NonPublic)!;
                    Await(() => paletteField.GetValue(window) is Window { IsVisible: true }, "the main window opens its real command palette");
                    var palette = (Window)paletteField.GetValue(window)!;
                    try
                    {
                        var input = palette.GetVisualDescendants().OfType<TextBox>().Single(item => item.Name == "PaletteSearchBox");
                        var results = palette.GetVisualDescendants().OfType<ListBox>().Single(item => item.Name == "PaletteResults");
                        input.Text = destination.Title;
                        Await(() => results.SelectedItem?.GetType().GetProperty("Label")?.GetValue(results.SelectedItem)
                            as string == destination.Title, "the requested thread is selected in the command palette");
                        input.Focus();
                        palette.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        Await(() => paletteField.GetValue(window) is null, "Enter invokes the selected palette command");
                    }
                    finally { if (palette.IsVisible) palette.Close(); }
                }

                async Task<WorkspaceTextSaveOutcome> DelayedSave(WorkspaceTextSnapshot snapshot, string content,
                    CancellationToken token)
                {
                    writes++;
                    await release.Task.WaitAsync(token);
                    return await WorkspaceTextEdit.SaveAsync(snapshot, content, token);
                }
            }

            if (threadNavigationFlush)
            {
                const string pending = "pending until sidebar conversation selection";
                const string external = "external changes must survive";
                const string draft = "still pending after conflict";
                var other = engine.CreateThread(project, "Fixture", "Switch conversation now", Selection);
                var flushedBeforeSwitch = false;
                void WatchThread(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (args.PropertyName == nameof(vm.ActiveThread) && vm.ActiveThread?.ThreadId == other.ThreadId)
                        flushedBeforeSwitch = File.ReadAllText(target) == pending;
                }
                editor.Text = pending;
                vm.PropertyChanged += WatchThread;
                try
                {
                    vm.SelectThreadCommand.Execute(other);
                    Await(() => vm.ActiveThread?.ThreadId == other.ThreadId, "the ordinary sidebar selection completed");
                }
                finally { vm.PropertyChanged -= WatchThread; }
                Require(flushedBeforeSwitch, "The closing file is saved before the selected conversation changes.");
                Require(File.ReadAllBytes(target).AsSpan().StartsWith(Encoding.UTF8.Preamble),
                    "saving during selection keeps the existing BOM");

                vm.SelectThreadCommand.Execute(thread);
                Await(() => vm.ActiveThread?.ThreadId == thread.ThreadId, "the original conversation can be selected again");
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(target), target, null, "", ""));
                Await(() => edit is { IsEffectivelyVisible: true, IsEnabled: true }, "the saved file can be reopened");
                Click(window, edit!);
                Await(() => editor.IsEffectivelyVisible && editor.Text == pending, "the freshly saved content is the editor baseline");
                File.WriteAllText(target, external, utf8Bom);
                editor.Text = draft;
                vm.SelectThreadCommand.Execute(other);
                var conflictStatus = inspector.FindControl<TextBlock>("InspectorTextSaveStatus")!;
                Await(() => conflictStatus.Text?.Contains("未覆盖", StringComparison.Ordinal) == true ||
                    conflictStatus.Text?.Contains("not overwritten", StringComparison.Ordinal) == true,
                    "navigation surfaces a real external write conflict");
                Require(vm.ActiveThread?.ThreadId == thread.ThreadId && editor.IsEffectivelyVisible && editor.Text == draft &&
                    File.ReadAllText(target) == external, "conflict does not lose the active draft or overwrite the other writer");
                return;
            }

            if (rejoinQueuedSave)
            {
                const string first = "first confirmed write";
                const string queued = "queued when leaving";
                const string newest = "newest reopened edit";
                var landed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var writes = new List<string>();
                Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = DelayFirstReceiptAsync;
                typeof(MainWindowViewModel).GetField("_writeInspectorText", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(vm, writer);
                try
                {
                    editor.Text = first;
                    Await(() => landed.Task.IsCompleted && File.ReadAllText(target) == first &&
                        vm.IsSavingInspectorText, "previous verified write reached the actual local file before its receipt");
                    if (typeWhileSaving)
                    {
                        editor.Focus();
                        editor.SelectAll();
                        window.KeyTextInput(queued);
                        Pump(50);
                        Require(editor.Text == queued, "Typing continues during a background native autosave.");
                    }
                    else
                    {
                        // Exercise the coordinator's rejoin even on the old UI that blocked typing.
                        editor.Text = queued;
                    }
                    var other = engine.CreateThread(project, "Fixture", "Retire the first editor", Selection);
                    vm.ActiveThread = other;
                    Require(!vm.IsInspectorTextEditing, "leaving stores the newer queued draft");
                    vm.ActiveThread = thread;
                    vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(target), target, null, "", ""));
                    Await(() => edit is { IsEffectivelyVisible: true, IsEnabled: true }, "the former file is reopened");
                    if (pendingRejoinDraft)
                    {
                        var point = Center(edit!, window);
                        Require(window.InputHitTest(point) is Avalonia.Visual hit &&
                            (ReferenceEquals(hit, edit) || edit!.IsVisualAncestorOf(hit)),
                            "physical Edit pointer owns the exact reopened file");
                    }
                    Click(window, edit!);
                    if (pendingRejoinDraft)
                    {
                        Require(vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ActiveInspectorFile?.FullPath == target &&
                            !release.Task.IsCompleted && writes.SequenceEqual([first]) && File.ReadAllText(target) == first &&
                            typeof(MainWindowViewModel).GetField("_inspectorEditCancellation", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .GetValue(vm) is CancellationTokenSource,
                            "actual edit request belongs to the same retained file while the earlier real disk write receipt remains held");
                        Console.WriteLine("native inspector pending rejoin preflight: exact physical Edit, previous real file write landed, newer retained draft, receipt held");
                        Require(vm.IsInspectorTextEditing && editor.IsEffectivelyVisible && editor.Text == queued &&
                            editor.IsReadOnly && save is { IsEffectivelyVisible: true, IsEnabled: false },
                            "native inspector pending rejoin red: latest retained draft is not visible read-only in the rejoining editor before the older save receipt");
                        Require(typeof(MainWindowViewModel).GetField("_inspectorEditSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .GetValue(vm) is null && !vm.CanReloadInspectorText,
                            "the mounted optimistic draft has not acquired a writable snapshot or reload authority");
                        if (pendingRejoinExternalReload)
                            Require(typeof(MainWindowViewModel).GetField("_inspectorExternalTextWatch", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .GetValue(vm) is null,
                                "the pending read-only owner has no admitted external-file watcher");
                        vm.SaveInspectorTextCommand.Execute(null);
                        vm.ReloadInspectorTextFromDiskCommand.Execute(null);
                        vm.CloseFileCommand.Execute(vm.ActiveInspectorFile);
                        Pump(80);
                        Require(writes.SequenceEqual([first]) && File.ReadAllText(target) == first && editor.Text == queued &&
                            vm.IsInspectorTextEditing && vm.ActiveInspectorFile?.FullPath == target && editor.IsEffectivelyVisible,
                            "direct save/reload/close commands cannot write, discard or rebase the pending draft");
                        Require(typeof(MainWindowViewModel).GetProperty("NeedsInspectorCloseFlush", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .GetValue(vm) is true, "the actual window-close guard recognizes the pending retained draft");
                        var closeFlush = (Task<bool>)typeof(MainWindowViewModel)
                            .GetMethod("FlushInspectorForWindowCloseAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(vm, null)!;
                        Await(() => closeFlush.IsCompleted, "the same actual window-close flush checks the pending editor");
                        Require(closeFlush.IsCompletedSuccessfully && !closeFlush.Result && editor.IsEffectivelyVisible &&
                            editor.IsReadOnly && editor.Text == queued && writes.SequenceEqual([first]) &&
                            File.ReadAllText(target) == first && !release.Task.IsCompleted,
                            "the window-close flush refuses to discard or save the pending draft before the earlier receipt");

                        if (!pendingRejoinConflict)
                        {
                            var cancelPending = inspector.FindControl<Button>("CancelInspectorTextEdit")!;
                            Require(cancelPending.IsEffectivelyVisible && cancelPending.IsEnabled,
                                "the user can stop waiting without losing the retained draft");
                            Click(window, cancelPending);
                            Await(() => !vm.IsInspectorTextEditing && edit is { IsEffectivelyVisible: true, IsEnabled: true },
                                "physical Cancel retires only the pending presentation");
                            Require(writes.SequenceEqual([first]) && File.ReadAllText(target) == first,
                                "cancelling the pending rejoin neither writes nor releases the earlier receipt");
                            Click(window, edit!);
                            Await(() => editor.IsEffectivelyVisible && editor.IsReadOnly && editor.Text == queued,
                                "fresh same-owner physical Edit immediately recovers the still-pending exact draft");

                            vm.ActiveThread = other;
                            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(neighbor), neighbor, null, "", ""));
                            Await(() => vm.ActiveThread?.ThreadId == other.ThreadId && !vm.IsInspectorTextEditing &&
                                !editor.IsEffectivelyVisible && vm.ActiveInspectorFile?.FullPath == neighbor &&
                                vm.InspectorFileText.Contains("untouched", StringComparison.Ordinal),
                                "peer owner displays only its exact real source, not the pending retained draft");
                            Require(writes.SequenceEqual([first]) && !release.Task.IsCompleted &&
                                File.ReadAllText(neighbor) == "untouched",
                                "retiring the pending editor does not write or release its previous receipt");
                            vm.ActiveThread = thread;
                            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(target), target, null, "", ""));
                            Await(() => edit is { IsEffectivelyVisible: true, IsEnabled: true }, "the original draft owner returns");
                            Click(window, edit!);
                            Await(() => editor.IsEffectivelyVisible && editor.IsReadOnly && editor.Text == queued &&
                                save is { IsEnabled: false }, "newest same-owner visit independently mounts the held draft");
                        }
                        else
                        {
                            const string external = "external writer during held receipt";
                            File.WriteAllText(target, external, utf8Bom);
                            release.TrySetResult();
                            Await(() => editor.IsEffectivelyVisible && !editor.IsReadOnly && editor.Text == queued &&
                                (vm.InspectorTextSaveStatus.Contains("未覆盖", StringComparison.Ordinal) ||
                                 vm.InspectorTextSaveStatus.Contains("not overwritten", StringComparison.Ordinal)),
                                "after the old receipt an external write conflict preserves the actual newer draft");
                            Require(File.ReadAllText(target) == external && File.ReadAllText(neighbor) == "untouched" &&
                                writes.SequenceEqual([first, queued]) &&
                                File.ReadAllBytes(target).AsSpan().StartsWith(Encoding.UTF8.Preamble),
                                "conflicting older receipt never authorizes overwriting unrelated external bytes");
                            return;
                        }
                    }
                    release.TrySetResult();
                    // A rejoining draft is now visible before its previous write receipt.
                    // Do not programmatically type through the read-only pending editor.
                    Await(() => editor.IsEffectivelyVisible && editor.Text == queued &&
                        !editor.IsReadOnly && save is { IsEnabled: true },
                        "the unsaved queued draft survived the rejoin");
                    if (!pendingRejoinDraft)
                        Require(vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ActiveInspectorFile?.FullPath == target &&
                            typeof(MainWindowViewModel).GetField("_inspectorEditSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .GetValue(vm) is WorkspaceTextSnapshot,
                            "the exact rejoined editor has acquired its admitted writable snapshot before typing");
                    editor.Focus();
                    editor.SelectAll();
                    window.KeyTextInput(newest);
                    Require(editor.Text == newest, "the same now-admitted editor receives the newest physical typing");
                    Await(() => File.ReadAllText(target) == newest, "The newest rejoined edit reaches disk after its prior pending write.");
                    Require(writes.SequenceEqual(new[] { first, newest }) &&
                        File.ReadAllBytes(target).AsSpan().StartsWith(Encoding.UTF8.Preamble),
                        "the final edit skips the superseded value and preserves the real file's UTF-8 BOM");
                    Console.WriteLine("native retained draft rejoin accepted: older real save receipt, newer queued draft, newest disk write and UTF-8 BOM preserved");
                    if (pendingRejoinDraft)
                    {
                        using var cold = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(fixture.FullName, "test.db"));
                        Require(cold.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                            cold.GetThread(other.ThreadId)!.Turns.Count == 0 && File.ReadAllText(neighbor) == "untouched",
                            "pending draft presentation creates no session or neighboring file mutation");

                        if (pendingRejoinExternalReload)
                        {
                            var snapshotField = typeof(MainWindowViewModel).GetField("_inspectorEditSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!;
                            var watcherField = typeof(MainWindowViewModel).GetField("_inspectorExternalTextWatch", BindingFlags.Instance | BindingFlags.NonPublic)!;
                            Await(() => !vm.IsSavingInspectorText && vm.CanReloadInspectorText && editor.IsEffectivelyVisible &&
                                !editor.IsReadOnly && editor.Text == newest && vm.InspectorTextDraft == newest &&
                                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ActiveInspectorFile?.FullPath == target,
                                "the exact rejoined editor is clean after its newest real save");
                            var saved = (WorkspaceTextSnapshot)snapshotField.GetValue(vm)!;
                            var revision = vm.InspectorTextReloadVersion;
                            Require(saved.Text == newest && saved.Utf8Bom && saved.FilePath == target &&
                                writes.SequenceEqual([first, newest]) && File.ReadAllText(target) == newest &&
                                File.ReadAllText(neighbor) == "untouched",
                                "the admitted clean snapshot belongs to the actual newest local saved file");
                            const string external = "external same-inode bytes after retained rejoin";
                            File.WriteAllText(target, external, utf8Bom);
                            var observed = Task.Run(() => WorkspaceTextEdit.ReadAsync(target, root)).GetAwaiter().GetResult();
                            Require(observed is { Utf8Bom: true } && observed.Identity == saved.Identity &&
                                observed.Digest != saved.Digest && observed.Text == external,
                                "actual external in-place write changed the saved file bytes without replacing its inode");
                            Console.WriteLine("native retained rejoin watcher preflight: exact admitted clean editor, newest real save, external same-inode bytes, no new app write");
                            Pump(700);
                            if (watcherField.GetValue(vm) is null && editor.IsEffectivelyVisible && !editor.IsReadOnly &&
                                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ActiveInspectorFile?.FullPath == target &&
                                vm.InspectorTextReloadVersion == revision && editor.Text == newest &&
                                File.ReadAllText(target) == external && writes.SequenceEqual([first, newest]))
                                Console.WriteLine("native retained rejoin watcher red: admitted editor lost its existing external reload watcher and still shows the previous revision");
                            Await(() => vm.InspectorTextReloadVersion > revision && vm.IsInspectorTextEditing &&
                                ReferenceEquals(inspector.FindControl<TextBox>("InspectorTextEditor"), editor) &&
                                editor.IsEffectivelyVisible && !editor.IsReadOnly && editor.Text == external &&
                                vm.InspectorTextDraft == external && vm.CanReloadInspectorText &&
                                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ActiveInspectorFile?.FullPath == target,
                                "the actual same clean rejoined editor automatically reloads external bytes without a Reload command");
                            var autosaveDelay = (TimeSpan)typeof(MainWindowViewModel)
                                .GetField("InspectorAutosaveDelay", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
                            Pump((int)autosaveDelay.TotalMilliseconds + 180);
                            Require(watcherField.GetValue(vm) is not null && !vm.IsSavingInspectorText &&
                                writes.SequenceEqual([first, newest]) &&
                                File.ReadAllBytes(target).SequenceEqual(utf8Bom.GetPreamble().Concat(utf8Bom.GetBytes(external))) &&
                                File.ReadAllText(neighbor) == "untouched" && cold.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                                cold.GetThread(other.ThreadId)!.Turns.Count == 0,
                                "automatic reload preserves exact external bytes, peer file, drafts' write count and sessions");
                            Console.WriteLine("native retained rejoin watcher accepted: admitted clean same editor automatically reloads external same-inode bytes, no extra app write or peer mutation");
                        }
                    }
                }
                finally { release.TrySetResult(); }
                return;

                async Task<WorkspaceTextSaveOutcome> DelayFirstReceiptAsync(WorkspaceTextSnapshot snapshot,
                    string content, CancellationToken token)
                {
                    writes.Add(content);
                    var outcome = await WorkspaceTextEdit.SaveAsync(snapshot, content, token);
                    if (writes.Count == 1)
                    {
                        landed.TrySetResult();
                        await release.Task;
                    }
                    return outcome;
                }
            }

            if (rejoinCompletedSave)
            {
                const string committed = "committed during inspector switch";
                var wrote = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var calls = 0;
                Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = DelayFirstReceiptAsync;
                typeof(MainWindowViewModel).GetField("_writeInspectorText",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, writer);
                try
                {
                    editor.Text = committed;
                    Await(() => wrote.Task.IsCompleted && File.ReadAllText(target) == committed && vm.IsSavingInspectorText,
                        "the first write reaches disk before its completion reaches the editor");
                    var other = engine.CreateThread(project, "Fixture", "Switch away temporarily", Selection);
                    vm.ActiveThread = other;
                    Require(!vm.IsInspectorTextEditing, "leaving the original thread shelves its draft");
                    release.TrySetResult();
                    Pump(80);

                    vm.ActiveThread = thread;
                    vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(target), target, null, "", ""));
                    Await(() => edit is { IsEffectivelyVisible: true, IsEnabled: true }, "reopening the original file joins its existing edit scope");
                    Click(window, edit!);
                    Await(() => editor.IsEffectivelyVisible && editor.Text == committed, "the reopened editor shows the committed draft");
                    Pump(700);
                    var notice = inspector.FindControl<TextBlock>("InspectorTextSaveStatus")!;
                    Require(calls == 1 && string.IsNullOrEmpty(notice.Text),
                        "rejoining a draft already present on disk does not retry it or report a false conflict");
                    editor.Text = "new edit after rejoining";
                    Await(() => File.ReadAllText(target) == "new edit after rejoining",
                        "the next edit saves against the actual current snapshot");
                    Require(calls == 2, "only a genuinely new edit writes again");
                }
                finally { release.TrySetResult(); }
                return;

                async Task<WorkspaceTextSaveOutcome> DelayFirstReceiptAsync(WorkspaceTextSnapshot snapshot,
                    string content, CancellationToken token)
                {
                    var first = ++calls == 1;
                    var outcome = await WorkspaceTextEdit.SaveAsync(snapshot, content, token);
                    if (first)
                    {
                        wrote.TrySetResult();
                        await release.Task;
                    }
                    return outcome;
                }
            }

            if (switchFlush)
            {
                const string pending = "first file pending before opening another file";
                editor.Text = pending;
                var switched = false;
                var savedWhenSwitched = false;
                void WatchSelection(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (e.PropertyName != nameof(vm.ActiveInspectorFile) || vm.ActiveInspectorFile?.FullPath != neighbor || switched)
                        return;
                    switched = true;
                    savedWhenSwitched = File.ReadAllText(target) == pending;
                }
                vm.PropertyChanged += WatchSelection;
                try
                {
                    vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(neighbor), neighbor, null, "", ""));
                    Await(() => switched, "opening another local file changes the actual native selection");
                }
                finally { vm.PropertyChanged -= WatchSelection; }
                Require(savedWhenSwitched, "opening another file flushes the previous draft before switching selection");
                Require(File.ReadAllText(neighbor) == "untouched", "the destination file is not modified by the previous editor");
                Await(() => vm.InspectorFileText.Contains("untouched", StringComparison.Ordinal),
                    "the newly selected file shows its own content");
                return;
            }

            if (backFlush)
            {
                const string pending = "save before returning";
                editor.Text = pending;
                var hidViewer = false;
                var savedWhenLeaving = false;
                void WatchTree(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (e.PropertyName != nameof(vm.IsFileViewerVisible) || vm.IsFileViewerVisible || hidViewer) return;
                    hidViewer = true;
                    savedWhenLeaving = File.ReadAllText(target) == pending;
                }
                vm.PropertyChanged += WatchTree;
                try
                {
                    Click(window, BackButton(), settleMs: 0);
                    Await(() => hidViewer, "the real Back button returns to the Files tree");
                }
                finally { vm.PropertyChanged -= WatchTree; }
                Require(savedWhenLeaving, "Back flushes the pending editor draft before showing the tree");

                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(target), target, null, "", ""));
                Await(() => vm.ActiveInspectorFile?.FullPath == target && vm.CanStartInspectorTextEdit &&
                    vm.InspectorFileText.Contains(pending, StringComparison.Ordinal),
                    "reopening the exact file shows its freshly saved bytes in clean preview");
                Await(() => edit is { IsEffectivelyVisible: true, IsEnabled: true } &&
                    edit.Bounds.Width > 0 && edit.Bounds.Height > 0 &&
                    window.InputHitTest(Center(edit, window)) is Avalonia.Visual hit &&
                    (hit == edit || edit.IsVisualAncestorOf(hit)), "the reopened Edit button has a live pointer hit target");
                Click(window, edit!);
                Await(() => vm.IsInspectorTextEditing && editor.IsEffectivelyVisible && editor.Text == pending,
                    "the reopened native file can be edited with the saved draft text");
                editor.Text = "keep this conflicting draft";
                File.WriteAllText(target, "externally changed content", utf8Bom);
                Click(window, BackButton(), settleMs: 0);
                var feedback = inspector.FindControl<TextBlock>("InspectorTextSaveStatus")!;
                Await(() => feedback.Text?.Contains("已变更", StringComparison.Ordinal) == true ||
                    feedback.Text?.Contains("changed", StringComparison.OrdinalIgnoreCase) == true, "Back explains an external conflict");
                Require(vm.IsFileViewerVisible && editor.IsEffectivelyVisible && editor.Text == "keep this conflicting draft" &&
                    File.ReadAllText(target) == "externally changed content", "a conflicted Back retains the editor and both versions");
                return;

                Button BackButton() => inspector.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && AutomationProperties.GetName(button) is "返回文件树" or "Back to Files");
            }

            if (closeInFlight || closeWithNeighbor)
            {
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var writes = new List<string>();
                var writer = (WorkspaceTextSnapshot snapshot, string content, CancellationToken token) =>
                    HoldFirstAsync(snapshot, content, token);
                typeof(MainWindowViewModel).GetField("_writeInspectorText",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, writer);

                editor.Text = "first autosave";
                Await(() => entered.Task.IsCompleted, "actual native autosave entered the controlled writer");
                vm.InspectorTextDraft = "latest draft";
                if (closeWithNeighbor)
                {
                    var active = vm.ActiveInspectorFile!;
                    var neighborTab = inspector.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("inspector-file-tab") &&
                        ReferenceEquals(button.Tag, keptNeighbor));
                    Require(keptNeighbor is not null && !neighborTab.Classes.Contains("preview") &&
                        vm.OpenFiles.Count == 2, "the independent kept tab remains mounted before the active file closes");
                    var expected = utf8Bom.GetPreamble().Concat(utf8Bom.GetBytes("latest draft")).ToArray();
                    var removed = false;
                    var bytesAtRemoval = false;
                    vm.InspectorOpenFileTabs.CollectionChanged += (_, args) =>
                    {
                        if (args.OldItems?.OfType<InspectorOpenFileTab>().Any(tab => ReferenceEquals(tab.File, active)) != true)
                            return;
                        removed = true;
                        bytesAtRemoval = File.ReadAllBytes(target).AsSpan().SequenceEqual(expected) &&
                            vm.OpenFiles.Count == 1 && ReferenceEquals(vm.OpenFiles[0], keptNeighbor);
                    };
                    var tab = inspector.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("inspector-file-tab") &&
                        ReferenceEquals(button.Tag, active));
                    var hitPoint = Center(tab, window);
                    Require(window.InputHitTest(hitPoint) is Avalonia.Visual hit &&
                        (ReferenceEquals(tab, hit) || tab.IsVisualAncestorOf(hit)), "the active file tab owns its context click");
                    window.MouseMove(hitPoint);
                    window.MouseDown(hitPoint, MouseButton.Right);
                    window.MouseUp(hitPoint, MouseButton.Right);
                    Await(() => tab.ContextMenu?.IsOpen == true, "the real active file tab context menu opens during autosave");
                    var closeItem = tab.ContextMenu!.Items.OfType<MenuItem>().Single(item =>
                        item.IsEffectivelyVisible && (item.Header is "Close file" or "关闭文件"));
                    Require(closeItem.Focus() && closeItem.IsFocused, "the native Close file action accepts focus");
                    var menuHost = TopLevel.GetTopLevel(closeItem)!;
                    menuHost.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    menuHost.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Require(vm.IsFileViewerVisible && ReferenceEquals(vm.ActiveInspectorFile, active) &&
                        !removed && File.ReadAllText(target) == "旧内容\n" && writes.SequenceEqual(["first autosave"]),
                        "closing from the real tab waits rather than dropping a held save or the active source");
                    release.SetResult();
                    Await(() => removed && ReferenceEquals(vm.ActiveInspectorFile, keptNeighbor) &&
                        vm.IsFileViewerVisible && vm.InspectorFileText.Contains("untouched", StringComparison.Ordinal),
                        "the close removes only the saved active file and leaves the unrelated kept tab selected");
                    Require(bytesAtRemoval && File.ReadAllBytes(target).AsSpan().SequenceEqual(expected) &&
                        File.ReadAllText(neighbor) == "untouched" && ReferenceEquals(neighborTab.Tag, keptNeighbor),
                        "the newest BOM-preserving bytes are already on disk when the active tab disappears");
                }
                else
                {
                    vm.CloseFileCommand.Execute(vm.ActiveInspectorFile);
                    Require(vm.IsFileViewerVisible && File.ReadAllText(target) == "旧内容\n" &&
                        writes.SequenceEqual(["first autosave"]), "closing waits rather than abandoning the in-flight write");
                    release.SetResult();
                    Await(() => !vm.IsFileViewerVisible && File.ReadAllText(target) == "latest draft",
                        "closing during autosave flushes the newest draft once before removing the file");
                }
                Require(writes.SequenceEqual(["first autosave", "latest draft"]),
                    "the newest draft is the second write, not discarded or duplicated");
                return;

                async Task<WorkspaceTextSaveOutcome> HoldFirstAsync(WorkspaceTextSnapshot snapshot,
                    string content, CancellationToken token)
                {
                    writes.Add(content);
                    if (writes.Count == 1)
                    {
                        entered.SetResult();
                        await release.Task.WaitAsync(token);
                    }
                    return await WorkspaceTextEdit.SaveAsync(snapshot, content, token);
                }
            }

            if (cancelAfterAutosave)
            {
                const string committed = "# Kept from autosave";
                const string pending = "# Discard this latest draft";
                var feedback = inspector.FindControl<TextBlock>("InspectorTextSaveStatus")!;
                editor.Text = committed;
                Await(() => feedback.Text is "已保存。" or "Saved." && !vm.IsSavingInspectorText,
                    "the first Markdown edit finishes autosave while the editor remains open");
                Require(File.ReadAllText(target) == committed && editor.IsEffectivelyVisible,
                    "the committed Markdown content is on disk before returning to preview");
                editor.Text = pending;
                var cancel = inspector.FindControl<Button>("CancelInspectorTextEdit")!;
                Click(window, cancel, settleMs: 0);
                Await(() => !vm.IsInspectorTextEditing, "Cancel returns to the existing file preview");
                Pump(650);
                Require(File.ReadAllText(target) == committed && vm.ActiveInspectorFile?.FullPath == target,
                    "Cancel keeps the saved text and never writes the discarded draft");
                Require(vm.InspectorFileText.Contains(committed, StringComparison.Ordinal) &&
                    !vm.InspectorFileText.Contains(pending, StringComparison.Ordinal) && string.IsNullOrEmpty(feedback.Text),
                    "the Markdown file preview shows the last autosaved text after leaving the editor");
                return;
            }

            if (readonlyRetry)
            {
                var originalAttributes = File.GetAttributes(target);
                var accessStatus = inspector.FindControl<TextBlock>("InspectorTextSaveStatus")!;
                bool PendingAccess() => accessStatus.Text?.Contains("只读", StringComparison.Ordinal) == true ||
                    accessStatus.Text?.Contains("read-only", StringComparison.OrdinalIgnoreCase) == true;
                File.SetAttributes(target, originalAttributes | FileAttributes.ReadOnly);
                try
                {
                    editor.Text = "pending until writable";
                    Await(() => PendingAccess() || accessStatus.Text?.Contains("无法保存", StringComparison.Ordinal) == true ||
                        accessStatus.Text?.Contains("Could not save", StringComparison.Ordinal) == true,
                        "save is paused for a read-only current file");
                    Require(File.ReadAllText(target) == "旧内容\n" && editor.Text == "pending until writable",
                        "the read-only file stays intact and the draft remains in the editor");
                }
                finally { File.SetAttributes(target, originalAttributes); }
                Await(() => File.ReadAllText(target) == "pending until writable",
                    "restoring write access saves the same pending draft automatically");
                Await(() => accessStatus.Text is "已保存。" or "Saved.", "the save accessStatus clears pending access");
                Require(editor.IsEffectivelyVisible, "access recovery does not retire the editor");

                File.SetAttributes(target, originalAttributes | FileAttributes.ReadOnly);
                try
                {
                    editor.Text = "another pending draft";
                    Await(PendingAccess, "a second draft can wait on write access");
                }
                finally { File.SetAttributes(target, originalAttributes); }
                File.WriteAllText(target, "external edit during permission recovery", utf8Bom);
                Await(() => accessStatus.Text?.Contains("已变更", StringComparison.Ordinal) == true ||
                    accessStatus.Text?.Contains("changed", StringComparison.OrdinalIgnoreCase) == true,
                    "access recovery does not override a content conflict");
                Require(File.ReadAllText(target) == "external edit during permission recovery" &&
                    editor.Text == "another pending draft", "existing content and draft survive the conflict");
                return;
            }

            if (closeTab)
            {
                editor.Text = "draft before closing Files tab";
                var savedWhenClosed = false;
                var tabWasRemoved = false;
                void DetectClose(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (tabWasRemoved || e.PropertyName != nameof(vm.ActiveRightPanelTab) || vm.ActiveRightPanelTab == "Files") return;
                    tabWasRemoved = true;
                    savedWhenClosed = File.ReadAllText(target) == "draft before closing Files tab";
                }
                vm.PropertyChanged += DetectClose;
                try
                {
                    vm.CloseInspectorTabCommand.Execute(vm.InspectorTabs.Single(tab => tab.Id == "Files"));
                    Await(() => tabWasRemoved, "the Files tab closes after its write");
                }
                finally { vm.PropertyChanged -= DetectClose; }
                Require(savedWhenClosed, "the pending edit is already saved when the Files tab is removed");
                editor.Text = "retired Files tab event";
                Pump(650);
                Require(File.ReadAllText(target) == "draft before closing Files tab",
                    "the retired Files editor never schedules another write");
                return;
            }

            if (close)
            {
                editor.Text = "pending at close 😀";
                vm.CloseFileCommand.Execute(vm.ActiveInspectorFile);
                Await(() => !vm.IsFileViewerVisible && File.ReadAllText(target) == "pending at close 😀",
                    "closing the active editor saves its pending edit before releasing the file");
                editor.Text = "stale change from retired editor";
                Pump(650);
                Require(File.ReadAllText(target) == "pending at close 😀",
                    "late changes from the retired editor do not change the file");

                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(target), target, null, "", ""));
                Await(() => edit is { IsEffectivelyVisible: true, IsEnabled: true }, "reopen the saved file");
                Click(window, edit!);
                Await(() => editor.IsEffectivelyVisible, "reopened file is editable");
                editor.Text = "pending conflict";
                File.WriteAllText(target, "external new version", utf8Bom);
                vm.CloseFileCommand.Execute(vm.ActiveInspectorFile);
                var feedback = inspector.FindControl<TextBlock>("InspectorTextSaveStatus")!;
                Await(() => feedback.Text?.Contains("已变更", StringComparison.Ordinal) == true ||
                            feedback.Text?.Contains("changed", StringComparison.OrdinalIgnoreCase) == true,
                    "close reports the external version conflict");
                Require(vm.IsFileViewerVisible && editor.IsEffectivelyVisible && editor.Text == "pending conflict" &&
                    File.ReadAllText(target) == "external new version", "a failed final save leaves the draft open");
                return;
            }

            if (autosave)
            {
                editor.Text = "first draft";
                Pump(80);
                editor.Text = "latest draft 😀";
                Pump(120);
                Require(File.ReadAllText(target) == "旧内容\n", "the debounce does not publish an intermediate draft");
                var feedback = inspector.FindControl<TextBlock>("InspectorTextSaveStatus")!;
                var pending = feedback.Text?.Contains("待保存", StringComparison.Ordinal) == true ||
                              feedback.Text?.Contains("pending", StringComparison.OrdinalIgnoreCase) == true;
                Await(() => File.ReadAllText(target) == "latest draft 😀", "coalesced edits persist without clicking Save");
                Await(() => feedback.Text is "已保存。" or "Saved.", "the native pending marker clears after the write");
                Require(pending && editor.IsEffectivelyVisible && editor.Text == "latest draft 😀",
                    "autosave reports pending and doesn't close the native editor");

                editor.Text = "newer draft";
                File.WriteAllText(target, "external replacement", utf8Bom);
                Await(() => feedback.Text?.Contains("已变更", StringComparison.Ordinal) == true ||
                            feedback.Text?.Contains("changed", StringComparison.OrdinalIgnoreCase) == true,
                    "autosave reports external revisions instead of overwriting");
                Require(File.ReadAllText(target) == "external replacement" && editor.Text == "newer draft",
                    "autosave preserves both the external revision and the unsaved draft");
                return;
            }
            const string changed = "改好的内容 😀\n第二行\n";
            editor.Text = changed;
            Require(File.ReadAllText(target) == "旧内容\n", "the file stays unchanged before an explicit save");
            Click(window, save!);
            Await(() => File.ReadAllText(target) == changed, "native save updates the existing selected path");
            Require(File.ReadAllBytes(target).AsSpan().StartsWith(utf8Bom.Preamble) &&
                    File.ReadAllText(neighbor) == "untouched", "native save preserves encoding and does not trim a filename into its neighbor");

            Await(() => edit!.IsEffectivelyVisible && edit.IsEnabled && !editor.IsEffectivelyVisible,
                "the saved file returns to the view state");
            Click(window, edit!);
            Await(() => editor.IsEffectivelyVisible && editor.Text == changed, "the saved file can be edited again");
            editor.Text = "user draft";
            File.WriteAllText(target, "agent wrote a newer version", utf8Bom);
            Click(window, save!);
            var status = inspector.FindControl<TextBlock>("InspectorTextSaveStatus");
            Await(() => status?.Text?.Contains("已变更", StringComparison.Ordinal) == true ||
                         status?.Text?.Contains("changed", StringComparison.OrdinalIgnoreCase) == true,
                "a pending local edit reports a newer disk revision");
            Require(File.ReadAllText(target) == "agent wrote a newer version" && editor.Text == "user draft",
                "saving a stale draft does not overwrite the newer file or erase the draft");
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, []);
            engine?.Dispose();
            fixture.Delete(recursive: true);
        }

        static void Await(Func<bool> predicate, string description)
        {
            for (var i = 0; i < 100 && !predicate(); i++) Pump(25);
            Require(predicate(), description);
        }
    }
}
