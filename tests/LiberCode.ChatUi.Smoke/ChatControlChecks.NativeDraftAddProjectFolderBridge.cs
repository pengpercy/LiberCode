using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDraftAddProjectFolderBridge(bool dark, bool lateCompletion = false, bool changedPath = false)
    {
        Require(OperatingSystem.IsLinux(), "The combined native integration bridge uses the Linux shortcut.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string draft = "Keep this owned unsent draft";
        var home = Directory.CreateTempSubdirectory("lc-draft-add-folder-bridge-");
        var previousHome = Environment.GetEnvironmentVariable("HOME");
        MainWindowViewModel? vm = null;
        MainWindow? window = null;
        try
        {
            Environment.SetEnvironmentVariable("HOME", home.FullName);
            Require(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) == home.FullName,
                "Only the isolated private home is available to the folder picker.");
            var first = home.CreateSubdirectory("OpenAI").FullName;
            var second = home.CreateSubdirectory("OpenSourced").FullName;
            var engine = new InMemoryOrchestrationEngine(initialThreads: null);
            var existing = engine.CreateThread("native-draft-folder-bridge", "Bridge Project", "Original conversation", Selection);
            vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = existing };
            var initialProjects = vm.Projects.ToArray();
            var origin = initialProjects.Single(project => project.Id == existing.ProjectId);
            Require(!origin.IsRemote && string.IsNullOrEmpty(origin.Location),
                "This existing local project has no checkout to probe or start.");
            var visit = typeof(MainWindowViewModel).GetProperty("ComposerDraftVisit", hidden)!;
            var queue = (IDictionary)typeof(MainWindowViewModel).GetField("_queues", hidden)!.GetValue(vm)!;
            var live = (IDictionary)typeof(MainWindowViewModel).GetField("_liveRuns", hidden)!.GetValue(vm)!;
            var simulated = (IDictionary)typeof(MainWindowViewModel).GetField("_simulatedRuns", hidden)!.GetValue(vm)!;
            Require(live.Count == 0 && simulated.Count == 0 && queue.Values.Cast<ICollection>().All(items => items.Count == 0),
                "The inert bridge has no running or queued provider work.");
            var main = new MainWindow
            {
                Width = 1400, Height = 850, DataContext = vm,
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
            };
            window = main;
            main.Show();
            main.Activate();

            var composer = main.FindControl<Composer>("ChatComposer")!;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var trigger = composer.FindControl<Button>("DraftProjectTrigger")!;
            var flyout = main.GetVisualDescendants().OfType<WorkspaceFlyout>().Single();
            var source = flyout.FindControl<TextBox>("ProjectSourceField")!;
            var local = flyout.FindControl<Button>("LocalFolderSource")!;
            var path = flyout.FindControl<TextBox>("ProjectPathField")!;
            var list = flyout.FindControl<ListBox>("ProjectFolderList")!;

            WaitFor(() => main.IsActive && editor.IsEffectivelyVisible,
                "The real MainWindow and original conversation composer are mounted.");
            Require(editor.Focus(), "The original editor owns new-conversation input.");
            Press(Key.N, RawInputModifiers.Control, PhysicalKey.N, "n");
            WaitFor(() => vm.ActiveThread is null && vm.IsProjectDraftOpen && ReferenceEquals(vm.DraftProject, origin) &&
                !vm.IsOverlayOpen && editor.IsFocused && trigger.IsEffectivelyVisible,
                "The real new-conversation shortcut leaves an unsent draft under the original named project.");
            main.KeyTextInput(draft);
            WaitFor(() => editor.Text == draft && vm.ComposerText == draft && editor.IsFocused,
                "Real typing produced the exact named project draft.");
            var originalVisit = (long)visit.GetValue(vm)!;
            var originalCaret = editor.CaretIndex;
            var originalSelectionStart = editor.SelectionStart;
            var originalSelectionEnd = editor.SelectionEnd;
            Require(originalCaret == draft.Length, "The draft caret is at the end of the physical input.");

            Click(main, trigger);
            WaitFor(() => trigger.ContextMenu is { IsOpen: true } open &&
                main.OpenedPopups.Any(popup => ReferenceEquals(popup.Child, open)),
                "Actual pointer activation opened the draft's native project menu.");
            var menu = trigger.ContextMenu!;
            var add = menu.Items.OfType<MenuItem>().Single(item =>
                item.DataContext is not ProjectOption && item.Header is "添加项目" or "Add project");
            WaitFor(() => add.IsEffectivelyVisible && add.IsEnabled && add.Bounds.Width > 0 && add.Bounds.Height > 0,
                "The existing Add project action is physically mounted.");
            var menuRoot = TopLevel.GetTopLevel(add) ?? throw new InvalidOperationException("No native project menu root.");
            var addPoint = add.TranslatePoint(new Point(add.Bounds.Width / 2, add.Bounds.Height / 2), menuRoot)
                ?? throw new InvalidOperationException("No mounted Add project hit point.");
            Require(menuRoot.InputHitTest(addPoint) is Visual hit && (ReferenceEquals(hit, add) || add.IsVisualAncestorOf(hit)),
                "The physical target belongs to this popup's Add project item.");
            menuRoot.MouseMove(addPoint);
            menuRoot.MouseDown(addPoint, MouseButton.Left);
            menuRoot.MouseUp(addPoint, MouseButton.Left);
            WaitFor(() => !menu.IsOpen && vm.IsAddProjectOpen && flyout.IsEffectivelyVisible &&
                source.IsEffectivelyVisible && source.IsFocused && local.IsEffectivelyVisible && local.IsEnabled,
                "Clicking the original popup's Add project item transfers focus into the real source overlay.");

            Click(main, local);
            WaitFor(() => path.IsEffectivelyVisible && path.IsFocused && list.IsEffectivelyVisible,
                "A real Local Folder click opens the actual folder path editor.");
            var rememberedFocus = typeof(WorkspaceFlyout).GetField("_projectReturnFocus", hidden)!.GetValue(flyout);
            var typed = Path.Combine(home.FullName, "op");
            var expected = Path.Combine(home.FullName, "Open");
            Press(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            main.KeyTextInput(typed);
            WaitFor(() => path.Text == typed && path.CaretIndex == typed.Length &&
                path.SelectionStart == path.SelectionEnd && path.IsFocused && Rows() && VisibleRows(),
                "Physical text entry publishes exactly the two private sibling folder rows without selecting either.");
            Press(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Require(vm.IsAddProjectOpen && path.Text == expected && path.CaretIndex == expected.Length &&
                path.IsFocused && list.SelectedItem is null,
                "Real Tab extends the same absolute parent basename only and leaves the folder input focused.");
            Console.WriteLine("Native draft folder bridge preflight: real menu and folder reached; Tab inserted the private common basename.");

            Press(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            WaitFor(() => !vm.IsOverlayOpen && !flyout.IsEffectivelyVisible && !menu.IsOpen,
                "Real Escape dismisses the folder overlay and leaves the old project popup closed.");
            Require(vm.Projects.SequenceEqual(initialProjects) && vm.Threads.Select(thread => thread.ThreadId).SequenceEqual([existing.ThreadId]) &&
                engine.ListThreads().Single().ThreadId == existing.ThreadId && engine.GetThread(existing.ThreadId)!.Turns.Count == 0 &&
                live.Count == 0 && simulated.Count == 0 && queue.Values.Cast<ICollection>().All(items => items.Count == 0),
                "The read-only bridge added no project, thread, queued prompt, provider execution or send.");

            Pump(160); // Observe the existing Loaded-priority restore, without re-focusing any editor.
            var focus = main.FocusManager?.GetFocusedElement();
            Console.WriteLine($"Native draft folder bridge focus: saved={DescribeFocus(rememberedFocus)}; returned={DescribeFocus(focus)}.");
            string DescribeFocus(object? candidate) => ReferenceEquals(candidate, editor) ? "draft editor" :
                ReferenceEquals(candidate, trigger) ? "draft project trigger" : ReferenceEquals(candidate, add) ?
                "retired popup action" : candidate?.GetType().Name ?? "none";
            var validAnchor = ReferenceEquals(focus, editor) && editor.IsFocused ||
                ReferenceEquals(focus, trigger) && trigger.IsFocused;
            if (ReferenceEquals(rememberedFocus, add) && focus is null)
                Console.WriteLine("Native draft folder bridge old: retired popup captured and no focus after Escape.");
            Require(vm.ActiveThread is null && vm.IsProjectDraftOpen && ReferenceEquals(vm.DraftProject, origin) &&
                (long)visit.GetValue(vm)! == originalVisit && vm.ComposerText == draft && editor.Text == draft &&
                editor.IsEffectivelyVisible && editor.CaretIndex == originalCaret &&
                editor.SelectionStart == originalSelectionStart && editor.SelectionEnd == originalSelectionEnd &&
                validAnchor && ReferenceEquals(focus, rememberedFocus) &&
                !main.OpenedPopups.Any(popup => ReferenceEquals(popup.Child, menu)),
                "Native draft folder bridge: cancel restores a live invoking anchor and retains the exact owned unsent draft, caret and selection.");

            Console.WriteLine("Native draft folder bridge accepted: owned physical menu, private folder Tab, Escape restores a live invoking anchor without changing the draft.");
            if (lateCompletion || changedPath) VerifyLateCompletion();

            void VerifyLateCompletion()
            {
                var requested = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var probe = typeof(MainWindowViewModel).GetProperty("LocalProjectContainerProbe", hidden)!;
                var adding = typeof(WorkspaceFlyout).GetField("_addingLocalProject", hidden)!;
                probe.SetValue(vm, new Func<string, CancellationToken, Task<bool>>((candidate, cancellation) =>
                {
                    requested.TrySetResult(candidate);
                    return release.Task.WaitAsync(cancellation);
                }));
                try
                {
                    Click(main, trigger);
                    WaitFor(() => trigger.ContextMenu is { IsOpen: true }, "the real draft trigger opens another menu visit");
                    var again = trigger.ContextMenu!;
                    var addAgain = again.Items.OfType<MenuItem>().Single(item => item.Header is "添加项目" or "Add project");
                    WaitFor(() => addAgain.IsEffectivelyVisible && addAgain.Bounds.Width > 0,
                        "the real Add project row is mounted in the second popup");
                    HitClick(addAgain);
                    WaitFor(() => vm.IsAddProjectOpen && local.IsEffectivelyVisible, "real popup selection opens Add project");
                    Click(main, local);
                    WaitFor(() => path.IsFocused && path.IsEffectivelyVisible, "the existing local-folder editor owns input");
                    Press(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                    main.KeyTextInput(first);
                    WaitFor(() => path.Text == first && path.IsFocused, "physical input selected the exact private existing directory");
                    var submit = ((Grid)path.Parent!).Children.OfType<Button>().Single(button =>
                        button.Classes.Contains("primary") && button.Content is ("添加项目" or "Add project"));
                    HitClick(submit);
                    WaitFor(() => requested.Task.IsCompletedSuccessfully && requested.Task.Result == first &&
                        adding.GetValue(flyout) is true && vm.IsAddProjectOpen,
                        "an actual local Add is awaiting the isolated exact-directory check");

                    if (changedPath)
                    {
                        Require(path.IsFocused || path.Focus(), "the real local path editor can receive a new choice while the earlier check is pending");
                        Press(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                        main.KeyTextInput(second);
                        WaitFor(() => path.Text == second && path.IsFocused && adding.GetValue(flyout) is true,
                            "actual keyboard edits supersede the pending first directory without another submission");
                        Press(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                        main.KeyTextInput(first);
                        WaitFor(() => path.Text == first && path.IsFocused && adding.GetValue(flyout) is true,
                            "the user typed back the same spelling, but did not submit it again");
                        release.TrySetResult(false);
                        WaitFor(() => adding.GetValue(flyout) is false, "the initial directory check and submission have settled");
                        Require(vm.Projects.SequenceEqual(initialProjects) && vm.IsAddProjectOpen && path.IsFocused &&
                            path.Text == first && vm.ActiveThread is null && ReferenceEquals(vm.DraftProject, origin) &&
                            (long)visit.GetValue(vm)! == originalVisit && vm.ComposerText == draft && editor.Text == draft &&
                            engine.ListThreads().Single().ThreadId == existing.ThreadId &&
                            engine.GetThread(existing.ThreadId)!.Turns.Count == 0 && live.Count == 0 && simulated.Count == 0 &&
                            queue.Values.Cast<ICollection>().All(items => items.Count == 0),
                            "native Add Project path edit red: changing the exact path away and back cannot register it without a new submit");
                        Console.WriteLine("Native Add Project keeps the latest physical path edit until a new explicit submission.");
                        return;
                    }
                    Press(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    WaitFor(() => !vm.IsOverlayOpen && !flyout.IsEffectivelyVisible, "physical Escape retires the still-pending overlay");
                    var sidebar = main.FindControl<WorkspaceSidebar>("Sidebar")!;
                    var otherFocus = sidebar.FindControl<TextBox>("ThreadSearchField")!;
                    WaitFor(() => otherFocus.IsEffectivelyVisible && otherFocus.Bounds.Width > 0,
                        "a different live local editor is mounted outside the retired overlay");
                    HitClick(otherFocus);
                    WaitFor(() => otherFocus.IsFocused && !editor.IsFocused && !vm.IsOverlayOpen,
                        "physical input moves to the exact sidebar focus, not to the composer");

                    release.TrySetResult(false);
                    WaitFor(() => adding.GetValue(flyout) is false, "the late directory check and original Add callback have drained");
                    var loadedDrained = false;
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => loadedDrained = true, Avalonia.Threading.DispatcherPriority.Background);
                    WaitFor(() => loadedDrained, "any Loaded-priority focus handoff after late completion has had its chance to run");
                    Require(otherFocus.IsFocused && !editor.IsFocused && !vm.IsOverlayOpen,
                        "native late Add Project focus red: a dismissed path submission cannot steal newer sidebar focus");
                    Require(vm.Projects.SequenceEqual(initialProjects) && vm.ActiveThread is null &&
                        ReferenceEquals(vm.DraftProject, origin) && (long)visit.GetValue(vm)! == originalVisit &&
                        vm.ComposerText == draft && editor.Text == draft &&
                        engine.ListThreads().Single().ThreadId == existing.ThreadId && engine.GetThread(existing.ThreadId)!.Turns.Count == 0 &&
                        live.Count == 0 && simulated.Count == 0 && queue.Values.Cast<ICollection>().All(items => items.Count == 0),
                        "the retired local request neither registers projects nor changes draft ownership or dispatches any work");
                    Console.WriteLine("Native late Add Project completion was retired without stealing new editor focus.");
                }
                finally
                {
                    release.TrySetResult(false);
                    probe.SetValue(vm, null);
                }
            }

            static void HitClick(Control control)
            {
                var root = TopLevel.GetTopLevel(control)!;
                var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
                Require(root.InputHitTest(center) is Visual hit &&
                    (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                    "the physical pointer hits the intended mounted control");
                root.MouseMove(center);
                root.MouseDown(center, MouseButton.Left);
                root.MouseUp(center, MouseButton.Left);
            }

            bool Rows() => list.SelectedItem is null && list.ItemsSource is ProjectFolderChoice[] rows &&
                rows.Length == 2 && rows.All(row => row.Icon == "FolderIcon") &&
                rows.Select(row => row.Path).Order(StringComparer.Ordinal).SequenceEqual([first, second]);

            bool VisibleRows() => list.GetVisualDescendants().OfType<ListBoxItem>().Count(item =>
                item.IsEffectivelyVisible && item.Bounds.Width > 0 && item.Bounds.Height > 0 &&
                item.DataContext is ProjectFolderChoice) == 2;

            void Press(Key key, RawInputModifiers mods, PhysicalKey physical, string? symbol)
            {
                main.KeyPress(key, mods, physical, symbol);
                main.KeyRelease(key, mods, physical, symbol);
                Pump(85);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            Environment.SetEnvironmentVariable("HOME", previousHome);
            home.Delete(recursive: true);
        }
    }
}
