using System.ComponentModel;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen keybindings.test.ts:151–153, CommandPalette.tsx:1774–1784.
    // Native adaptation: already-mounted owned Files tree, not browser modal.
    internal static void NativeProjectContentShortcut()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string alpha = "contents-alpha", beta = "contents-beta", needle = "OwnNeedle42";
        const string alphaDraft = "Keep alpha's draft.", betaDraft = "Keep beta's draft.";
        const string ownedName = "owned.ts", peerName = "peer.ts";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory(alpha);
        var other = fixture.Root.CreateSubdirectory(beta);
        var owned = Path.Combine(root.FullName, ownedName);
        var peer = Path.Combine(other.FullName, peerName);
        File.WriteAllText(owned, "preamble\nlet " + needle + " = 42;\n");
        File.WriteAllText(peer, "let " + needle + " = 99;\n");
        var ownedBytes = File.ReadAllBytes(owned);
        var peerBytes = File.ReadAllBytes(peer);
        var database = Path.Combine(fixture.Root.FullName, "shortcut.sqlite");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSettings([("project.location:" + alpha, root.FullName), ("project.location:" + beta, other.FullName),
            ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
        foreach (var id in new[] { alpha, beta })
            store.WriteSetting(ProjectConfiguration.SettingKey(id), new ProjectConfiguration { Pinned = true }.Serialize());
        var home = store.CreateThread(alpha, alpha, "Alpha files", Selection);
        var foreign = store.CreateThread(beta, beta, "Beta files", Selection);
        store.WriteComposerDraft(home.ThreadId, alphaDraft);
        store.WriteComposerDraft(foreign.ThreadId, betaDraft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = home, IsRightPanelOpen = true, IsTerminalOpen = false, IsSidebarOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var work = typeof(MainWindowViewModel).GetField("_projectSearchWork", hidden)!;
        var window = new MainWindow { Width = 1320, Height = 850, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(150);
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var filename = inspector.FindControl<TextBox>("FileTreeSearchField")!;
            var content = inspector.FindControl<TextBox>("FilesContentSearchField")!;
            var mode = inspector.FindControl<ToggleButton>("FilesContentSearchModeButton")!;
            var status = inspector.FindControl<TextBlock>("FilesContentSearchStatus")!;
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            var chord = mod | RawInputModifiers.Shift;

            vm.SelectInspectorTabCommand.Execute("Files");
            WaitFor(() => window.IsActive && filename.IsEffectivelyVisible && mode.IsChecked == false &&
                vm.VisibleFileTreeNodes.Any(row => row.RelativePath == ownedName) && editor.Text == alphaDraft,
                "the actual owned Files tree and original composer draft mount");
            Enter(filename, "owned");
            WaitFor(() => vm.VisibleFileTreeNodes.Select(row => row.RelativePath).SequenceEqual([ownedName]),
                "the original filename mode filters the current checkout");
            Click(window, mode);
            WaitFor(() => mode.IsChecked == true && content.IsEffectivelyVisible, "existing pointer Contents mode mounts");
            Enter(content, needle);
            WaitFor(() => Matches(ownedName, 2) && work.GetValue(vm) is null,
                "existing real Contents scan returns only the owned local file and exact literal range");
            Click(window, mode);
            WaitFor(() => mode.IsChecked == false && filename.IsEffectivelyVisible && vm.FileContentSearchResults.Count == 0 &&
                work.GetValue(vm) is null, "existing pointer close retires scan and restores filename mode");
            Require(vm.FileContentSearchQuery == needle && filename.Text == "owned" && Original(),
                "inactive content field retains its old query, but no file/owner/draft changed");

            // Duplicate configured project chords are intentionally inert and
            // must not fall through to this newly supported native shortcut.
            var project = vm.Projects.Single(row => row.Id == alpha);
            var saved = project.Configuration;
            project.Configuration = saved with { Actions = [
                new ProjectAction("a", "A", "", Shortcut: "mod+shift+f"),
                new ProjectAction("b", "B", "", Shortcut: "mod+shift+f")] };
            try
            {
                Require(editor.Focus(), "actual composer takes focus for configured chord");
                Press(Key.F, PhysicalKey.F, "F", chord);
                Require(!vm.IsFileContentSearchMode && editor.IsFocused && vm.Terminals.Count == 0 && Original(),
                    "ambiguous configured project chord never executes or enters Contents");
            }
            finally { project.Configuration = saved; }
            var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
            presenter.PreeditText = "未确定";
            try { Press(Key.F, PhysicalKey.F, "F", chord); }
            finally { presenter.PreeditText = ""; }
            Require(!vm.IsFileContentSearchMode && editor.IsFocused && Original(),
                "synthetic preedit owns the gesture rather than entering Contents");
            Press(Key.ImeProcessed, PhysicalKey.F, null, chord);
            Require(!vm.IsFileContentSearchMode && editor.IsFocused && Original(),
                "processed key with physical F cannot claim Contents");

            var changes = new List<string>();
            PropertyChangedEventHandler watch = (_, args) =>
            {
                if (args.PropertyName == nameof(MainWindowViewModel.FileContentSearchStatus))
                    changes.Add(vm.FileContentSearchStatus);
            };
            vm.PropertyChanged += watch;
            try
            {
                Console.WriteLine("native project content shortcut preflight: real filename mode and existing Contents scan, exact local match, hidden old query, guarded custom chord and synthetic composition; unchanged drafts and source bytes");
                Press(Key.F, PhysicalKey.F, "F", chord);
                if (!vm.IsFileContentSearchMode && editor.IsFocused && filename.IsEffectivelyVisible && work.GetValue(vm) is null)
                    throw new InvalidOperationException("native project content shortcut red: Mod+Shift+F cannot enter owned Files Contents");
                WaitFor(() => vm.IsFileContentSearchMode && mode.IsChecked == true && content.IsFocused &&
                    content.IsEffectivelyVisible && !filename.IsEffectivelyVisible,
                    "physical Mod+Shift+F enters and focuses the existing mounted Contents field");
                Require(string.IsNullOrEmpty(content.Text) && vm.FileContentSearchQuery == "" &&
                    vm.FileContentSearchResults.Count == 0 && work.GetValue(vm) is null &&
                    changes.All(string.IsNullOrEmpty) && (status.Text is null or "") && Original(),
                    "fresh shortcut cannot reuse the hidden old query or start a scan before typing");
            }
            finally { vm.PropertyChanged -= watch; }

            // Reentrant bindings are real synchronous observers of this
            // public view-model property, not a mocked shortcut or scanner.
            Click(window, mode);
            WaitFor(() => !vm.IsFileContentSearchMode && filename.IsEffectivelyVisible &&
                work.GetValue(vm) is null, "close current Contents before reentry witness");
            vm.FileContentSearchQuery = needle;
            Require(vm.FileContentSearchQuery == needle && editor.Focus(), "hidden query and original composer owner");
            var restored = false;
            PropertyChangedEventHandler restoreQuery = (_, args) =>
            {
                if (!restored && args.PropertyName == nameof(MainWindowViewModel.FileContentSearchQuery) &&
                    vm.FileContentSearchQuery == "")
                {
                    restored = true;
                    vm.FileContentSearchQuery = needle;
                }
            };
            changes.Clear();
            vm.PropertyChanged += watch;
            vm.PropertyChanged += restoreQuery;
            try
            {
                Press(Key.F, PhysicalKey.F, "F", chord);
                Require(restored && !vm.IsFileContentSearchMode && editor.IsFocused &&
                    vm.FileContentSearchQuery == needle && vm.FileContentSearchResults.Count == 0 &&
                    work.GetValue(vm) is null && changes.All(string.IsNullOrEmpty) && Original(),
                    "synchronous query restoration refuses mode activation before any stale scan");
            }
            finally { vm.PropertyChanged -= restoreQuery; vm.PropertyChanged -= watch; }

            // Synthetic target-availability delay forces the existing posted
            // focus path. An actual routed key queued first on the same
            // composer must retire that intent, even once the field is enabled.
            editor.CaretIndex = editor.Text!.Length;
            editor.SelectionStart = editor.CaretIndex;
            editor.SelectionEnd = editor.CaretIndex;
            var caretBefore = editor.CaretIndex;
            var delayedTarget = false;
            var newInput = false;
            PropertyChangedEventHandler newerInput = (_, args) =>
            {
                if (!delayedTarget && args.PropertyName == nameof(MainWindowViewModel.IsFileContentSearchMode) &&
                    vm.IsFileContentSearchMode)
                {
                    Require(editor.IsFocused, "same actual composer retains focus at mode-change notification");
                    delayedTarget = true;
                    content.SetCurrentValue(InputElement.IsEnabledProperty, false);
                    Dispatcher.UIThread.Post(() =>
                    {
                        Require(editor.IsFocused && !content.IsEffectivelyEnabled,
                            "target was unavailable for immediate focus, composer still owns actual input");
                        newInput = true;
                        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
                        window.KeyRelease(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
                        content.SetCurrentValue(InputElement.IsEnabledProperty, true);
                    }, DispatcherPriority.Input);
                }
            };
            vm.PropertyChanged += newerInput;
            try { Press(Key.F, PhysicalKey.F, "F", chord); }
            finally
            {
                vm.PropertyChanged -= newerInput;
                content.SetCurrentValue(InputElement.IsEnabledProperty, true);
            }
            Require(delayedTarget && newInput && vm.IsFileContentSearchMode && editor.IsFocused && !content.IsFocused &&
                editor.CaretIndex < caretBefore && vm.FileContentSearchQuery == "" &&
                work.GetValue(vm) is null && Original(),
                "newer physical same-source caret input retains focus and no deferred steal");
            Press(Key.F, PhysicalKey.F, "F", chord);
            WaitFor(() => content.IsFocused && vm.IsFileContentSearchMode && string.IsNullOrEmpty(content.Text),
                "fresh intent after newer input can focus existing Contents");
            Console.WriteLine("native project content shortcut reentries: restored hidden query refused before scan; delayed target and newer real same-source caret input retain focus, next explicit shortcut focuses");
            Enter(content, needle);
            WaitFor(() => Matches(ownedName, 2) && work.GetValue(vm) is null,
                "typed query runs existing local scan and mounts exact result");
            var results = vm.FileContentSearchResults;
            Require(editor.Focus(), "composer returns to original durable draft");
            Press(Key.F, PhysicalKey.F, "F", chord);
            WaitFor(() => content.IsFocused, "repeat refocuses active native Contents field");
            Require(ReferenceEquals(results, vm.FileContentSearchResults) && vm.FileContentSearchQuery == needle &&
                work.GetValue(vm) is null && Original(), "repeat never clears active query or reruns search");

            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            Button? ThreadButton(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Height > 0 &&
                button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
            WaitFor(() => ThreadButton(foreign.ThreadId) is not null, "actual peer sidebar row mounts");
            Click(window, ThreadButton(foreign.ThreadId)!);
            WaitFor(() => vm.ActiveThread?.ThreadId == foreign.ThreadId && editor.Text == betaDraft,
                "actual sidebar pointer changes to independent peer");
            vm.SelectInspectorTabCommand.Execute("Files");
            WaitFor(() => vm.IsFilesTab && vm.IsFileTreeVisible && mode.IsEffectivelyVisible &&
                vm.FileContentSearchResults.Count == 0 && work.GetValue(vm) is null && vm.FileContentSearchQuery == "",
                "switching real project retires previous query and results");
            if (mode.IsChecked == true) Click(window, mode);
            WaitFor(() => filename.IsEffectivelyVisible && vm.VisibleFileTreeNodes.Any(row => row.RelativePath == peerName),
                "distinct peer's actual tree mounts with no old result");
            Require(filename.Focus(), "peer filename field owns next physical shortcut");
            Press(Key.F, PhysicalKey.F, "F", chord);
            WaitFor(() => content.IsFocused && vm.IsFileContentSearchMode && string.IsNullOrEmpty(content.Text),
                "shortcut from peer filename field reaches only peer Contents input");
            Enter(content, needle);
            WaitFor(() => Matches(peerName, 1) && work.GetValue(vm) is null,
                "peer search sees the same token only in its own root");
            Press(Key.Down, PhysicalKey.ArrowDown, null, RawInputModifiers.None);
            Press(Key.Enter, PhysicalKey.Enter, null, RawInputModifiers.None);
            WaitFor(() => vm.ActiveInspectorFile is { LineRange: "1", Column: 5 } file &&
                file.FullPath == peer && vm.IsFileViewerVisible &&
                vm.InspectorFileLines.Any(line => line.Number == 1 && line.IsTarget),
                "actual Down and Enter opens chosen peer source and location");
            var currentFile = vm.ActiveInspectorFile;
            Require(editor.Focus(), "peer composer focuses while source remains open");
            Press(Key.F, PhysicalKey.F, "F", chord);
            Require(vm.IsFileViewerVisible && ReferenceEquals(currentFile, vm.ActiveInspectorFile) &&
                editor.IsFocused && !content.IsEffectivelyVisible && Original(),
                "shortcut cannot bypass an open source viewer or route to another project");
            Console.WriteLine("native project content shortcut accepted: existing scoped Files mode, fresh typing only, repeat and peer ownership, exact source location, no open-viewer bypass");

            bool Matches(string path, int line) => vm.FileContentSearchResults is [var match] &&
                match.RelativePath == path && match.LineNumber == line && match.Ranges is [{ Start: 4, End: 15 }] &&
                inspector.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                    button.Name == "FilesContentSearchResult" && ReferenceEquals(button.DataContext, match) &&
                    button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                    button.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == path));
            bool Original() => File.ReadAllBytes(owned).SequenceEqual(ownedBytes) &&
                File.ReadAllBytes(peer).SequenceEqual(peerBytes) &&
                observer.ReadComposerDraft(home.ThreadId) == alphaDraft && observer.ReadComposerDraft(foreign.ThreadId) == betaDraft &&
                observer.ListThreads().Count == 2 && observer.ListThreads().All(thread => thread.Turns.Count == 0) &&
                observer.ReadComposerQueue().Count == 0 &&
                editor.Text == (vm.ActiveThread?.ThreadId == home.ThreadId ? alphaDraft : betaDraft);
            void Enter(TextBox input, string value)
            {
                Require(input.Focus(), "actual search input takes focus");
                input.SelectAll();
                window.KeyTextInput(value); Pump(100);
            }
            void Press(Key key, PhysicalKey physical, string? symbol, RawInputModifiers modifiers)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol);
                Pump(130);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
