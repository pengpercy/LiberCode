using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteGoToFile()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string alpha = "alpha", beta = "beta";
        const string draft = "Keep the original conversation draft.";
        const string betaDraft = "Independent beta draft.";
        const string knownName = "loaded-owned.txt", lateName = "late-not-in-tree.txt", foreignName = "peer-only.txt";
        const string knownText = "The exact owned Files content.";
        const string historyKey = "palette.thread-picks.v1";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory(alpha);
        var peerCheckout = fixture.Root.CreateSubdirectory(beta);
        var child = checkout.CreateSubdirectory("child");
        var knownPath = Path.Combine(child.FullName, knownName);
        var latePath = Path.Combine(child.FullName, lateName);
        var foreignPath = Path.Combine(peerCheckout.FullName, foreignName);
        File.WriteAllText(knownPath, knownText);
        File.WriteAllText(foreignPath, "Outside the active checkout.");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "palette.db"));
        store.WriteSetting("language", "English");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + alpha, checkout.FullName);
        store.WriteSetting("project.location:" + beta, peerCheckout.FullName);
        store.WriteSetting(ProjectConfiguration.SettingKey(alpha), new ProjectConfiguration { Pinned = true }.Serialize());
        var active = store.CreateThread(alpha, alpha, "Active owner", Selection);
        var peer = store.CreateThread(beta, beta, "Peer owner", Selection);
        store.WriteComposerDraft(active.ThreadId, draft);
        Require(store.WriteProjectComposerDraft(beta, betaDraft, previousRevision: null) is not null, "beta owns a separate durable draft");
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(active.ThreadId), IsRightPanelOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var setLanguage = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText")!.GetMethod("SetLanguage")!;
        setLanguage.Invoke(null, ["English"]);
        var window = new MainWindow { Width = 1250, Height = 820, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            vm.SelectInspectorTabCommand.Execute("Files");
            Button? FolderButton() => inspector.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                button.IsEffectivelyVisible && button.DataContext is FileTreeNode { IsDirectory: true, RelativePath: "child" } &&
                ReferenceEquals(button.Command, vm.ActivateFileTreeNodeCommand));
            WaitFor(() => window.IsActive && FolderButton() is not null && editor.Text == draft,
                "the actual Files tree and untouched original editor are mounted");
            Click(window, FolderButton()!);
            WaitFor(() => vm.VisibleFileTreeNodes.Any(node => node.Name == knownName), "actual Files loads the owned child once");
            var loaded = vm.VisibleFileTreeNodes.ToArray();
            File.WriteAllText(latePath, "Should not be discovered by the palette.");
            Require(!vm.VisibleFileTreeNodes.Any(node => node.Name == lateName), "late sentinel is absent from the loaded tree");
            var locations = store.ReadProjectLocations().OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
            var openFile = vm.ActiveInspectorFile;
            var initialRoute = vm.ActiveRightPanelTab;
            var initialFiles = vm.OpenFiles.ToArray();
            var sourceBytes = new[] { knownPath, latePath, foreignPath }.ToDictionary(path => path, File.ReadAllBytes);
            var pickHistory = store.ReadSetting(historyKey);
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

            var (popup, query, results) = OpenRoot();
            Require(query.PlaceholderText == "Search commands…" || AutomationProperties.GetName(query) == "Search commands",
                "actual English root command query is visible");
            popup.KeyPress(Key.P, primary, PhysicalKey.P, "p");
            popup.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
            WaitFor(() => InFiles(popup, query, results), "existing physical Mod+P routes into the actual loaded Files picker");
            Require(results.SelectedIndex == -1 && ReferenceEquals(Popup(), popup) && Unchanged(),
                "preexisting physical file mode has exact loaded local rows and no implicit selection");
            Press(popup, Key.Escape, PhysicalKey.Escape);
            WaitFor(() => Popup() is null && window.IsActive, "closing the old direct file path restores the owner");

            (popup, query, results) = OpenRoot();
            SearchRoot(popup, query, results, "go to file");
            Require(Unchanged(), "baseline preflight leaves the registered owner, real tree, independent drafts and history intact");
            Console.WriteLine("native Go to file preflight: real English root and physical Mod+P picker; actual loaded owned child and unscanned/foreign sentinels; real filtered command result settled; unchanged source bytes and durable drafts");
            var action = results.Items.Cast<object>().SingleOrDefault(item => Label(item) == "Go to file");
            if (action is null)
                throw new InvalidOperationException("native Go to file red: root search has no Go to file action");
            SelectAction(popup, results, action);
            Require(query.IsFocused && results.GetVisualDescendants().OfType<ListBoxItem>().Any(row =>
                row.IsEffectivelyVisible && row.Bounds.Width > 0 && row.Bounds.Height > 0 &&
                ReferenceEquals(row.DataContext, action) && AutomationProperties.GetName(row) == "Go to file" &&
                AutomationProperties.GetHelpText(row)?.Contains(vm.ShortcutModifier + "P", StringComparison.Ordinal) == true),
                "the actual mounted action exposes its precise label and existing file keyboard shortcut");
            Press(popup, Key.Enter, PhysicalKey.Enter);
            WaitFor(() => InFiles(popup, query, results), "selected Go to file action replaces the same root modal with the existing file picker");
            Require(ReferenceEquals(Popup(), popup) && popup.IsVisible && results.SelectedIndex == -1 &&
                window.OwnedWindows.Count(owner => owner.IsVisible) == 1 && Unchanged(),
                "the action keeps one modal, clears command search and cannot implicitly open a file");
            Press(popup, Key.Enter, PhysicalKey.Enter);
            Require(ReferenceEquals(Popup(), popup) && results.SelectedIndex == -1, "blank Enter after action is inert");
            foreach (var denied in new[] { lateName, foreignName })
            {
                SearchFiles(popup, query, results, denied, expectOwned: false);
                Press(popup, Key.Enter, PhysicalKey.Enter);
                Require(ReferenceEquals(Popup(), popup) && Unchanged(), "Enter on unmatched rows preserves all owner state");
                // Independently prove each forbidden query removes a genuinely
                // mounted positive row. Consecutive empty LINQ ToArray results
                // may legally share Array.Empty, so alternate real results;
                // never mistake array identity reuse for stale query results.
                SearchFiles(popup, query, results, knownName, expectOwned: true);
                Press(popup, Key.Enter, PhysicalKey.Enter);
                Require(ReferenceEquals(Popup(), popup) && results.SelectedIndex == -1 && Unchanged(),
                    "exact current query is not implicit file selection");
            }
            Press(popup, Key.Down, PhysicalKey.ArrowDown);
            WaitFor(() => results.SelectedIndex == 0, "one deliberate physical Down selects the real owned row");
            Press(popup, Key.Enter, PhysicalKey.Enter);
            WaitFor(() => Popup() is null && vm.ActiveInspectorFile?.FullPath == knownPath &&
                vm.InspectorFileText.Contains(knownText, StringComparison.Ordinal),
                "only selected real owned file opens through the existing native preview");
            Require(PersistentUnchanged(), "explicit file selection preserves both drafts, exact source bytes, picks, queue and history");

            (popup, query, results) = OpenRoot();
            SearchRoot(popup, query, results, "quick open");
            var aliasAction = results.Items.Cast<object>().SingleOrDefault(item => Label(item) == "Go to file");
            Require(aliasAction is not null, "upstream quick open alias finds the same real action");
            SelectAction(popup, results, aliasAction!);
            Press(popup, Key.Enter, PhysicalKey.Enter);
            WaitFor(() => InFiles(popup, query, results), "the alias enters the same existing picker");
            Press(popup, Key.Escape, PhysicalKey.Escape);
            WaitFor(() => Popup() is null && window.IsActive, "alias file mode can cancel normally");
            Require(PersistentUnchanged() && vm.ActiveInspectorFile?.FullPath == knownPath,
                "alias search and cancellation leave previously selected preview and durable owner state intact");
            Console.WriteLine("native Go to file accepted: genuine searchable same-modal file action, explicit selection only, owned loaded snapshot, no foreign/late rows or state mutation; quick open alias");

            bool InFiles(Window owner, TextBox input, ListBox list) =>
                Named<Button>(owner, "PaletteAddProjectMode") is { IsEffectivelyVisible: true } &&
                input.IsFocused && input.PlaceholderText == "Search files" && string.IsNullOrEmpty(input.Text) &&
                list.ItemCount == 1 && Label(list.Items[0]) == knownName && MountedRow(list, list.Items[0]!) &&
                VisibleTexts(list).Contains(knownName) && VisibleTexts(owner).Contains("Showing loaded files only.") &&
                !VisibleTexts(list).Contains(lateName) && !VisibleTexts(list).Contains(foreignName);
            bool PersistentUnchanged() => vm.ActiveThread?.ThreadId == active.ThreadId && editor.Text == draft &&
                !vm.IsProjectDraftOpen && !vm.IsAddProjectOpen && store.ReadComposerDraft(active.ThreadId) == draft &&
                store.ReadProjectComposerDraft(beta)?.Body == betaDraft && store.ReadComposerQueue().Count == 0 &&
                store.ListThreads().Count == 2 && store.ListThreads().All(thread => thread.Turns.Count == 0) &&
                store.GetThread(peer.ThreadId) is not null && store.ReadSetting(historyKey) == pickHistory &&
                store.ReadProjectLocations().OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(locations) &&
                sourceBytes.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value));
            bool Unchanged() => PersistentUnchanged() && vm.ActiveRightPanelTab == initialRoute &&
                ReferenceEquals(vm.ActiveInspectorFile, openFile) && vm.OpenFiles.SequenceEqual(initialFiles) &&
                vm.VisibleFileTreeNodes.SequenceEqual(loaded);
            Window? Popup() => window.OwnedWindows.SingleOrDefault(owner => owner.IsVisible &&
                Named<TextBox>(owner, "PaletteSearchBox") is not null);
            (Window, TextBox, ListBox) OpenRoot()
            {
                window.Activate();
                window.KeyPress(Key.P, primary | RawInputModifiers.Shift, PhysicalKey.P, "p");
                WaitFor(() => Popup() is { } owner && Named<TextBox>(owner, "PaletteSearchBox") is { IsFocused: true } &&
                    Named<ListBox>(owner, "PaletteResults") is { ItemCount: > 0 }, "actual physical command shortcut opens its root modal");
                var owner = Popup()!;
                // The opening key-up is delivered to the focused modal, not
                // its now inactive owner. Unmodified next Ctrl+P is a new chord.
                owner.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
                Pump(100);
                var input = Named<TextBox>(owner, "PaletteSearchBox")!;
                var list = Named<ListBox>(owner, "PaletteResults")!;
                WaitFor(() => input.IsFocused && string.IsNullOrEmpty(input.Text) &&
                    list.Items.Cast<object>().Any(item => Label(item) == "Search conversations" && MountedRow(list, item)) &&
                    VisibleTexts(list).Contains("Search conversations"), "actual root mounts an identifiable existing command");
                return (owner, input, list);
            }
            static void SearchRoot(Window owner, TextBox input, ListBox list, string value)
            {
                var previous = list.ItemsSource;
                Require(previous is not null && list.Items.Cast<object>().Any(item => Label(item) == "Search conversations"),
                    "root catalog snapshot is established before physical input");
                owner.KeyTextInput(value);
                Pump(100);
                WaitFor(() =>
                {
                    if (input.Text != value || !input.IsFocused || list.ItemsSource is null ||
                        ReferenceEquals(list.ItemsSource, previous) ||
                        list.Items.Cast<object>().Any(item => Label(item) == "Search conversations") ||
                        VisibleTexts(list).Contains("Search conversations")) return false;
                    // Empty search must visibly finish asynchronous thread
                    // message ranking; a nonempty search must show a real row.
                    if (list.ItemCount == 0)
                        return list.SelectedIndex == -1 && VisibleTexts(owner).Contains("No matching commands.") &&
                            !list.GetVisualDescendants().OfType<ListBoxItem>().Any(row => row.IsEffectivelyVisible && row.DataContext is not null);
                    return !VisibleTexts(owner).Contains("Searching thread messages…") &&
                        list.Items.Cast<object>().Any(item => MountedRow(list, item)) &&
                        VisibleTexts(owner).Contains("Use arrow keys to navigate, Enter to run, and Escape to close.");
                }, "actual command result list replaced obsolete root rows, rendered filtered results and settled visible search status");
            }
            static void SearchFiles(Window owner, TextBox input, ListBox list, string value, bool expectOwned)
            {
                var previous = list.ItemsSource;
                input.SelectAll();
                owner.KeyTextInput(value);
                Pump(100);
                try
                {
                    WaitFor(() => input.Text == value && input.IsFocused && list.ItemsSource is not null &&
                        !ReferenceEquals(list.ItemsSource, previous) && list.SelectedIndex == -1 &&
                        (expectOwned ? list.ItemCount == 1 && Label(list.Items[0]) == value &&
                            MountedRow(list, list.Items[0]!) && VisibleTexts(list).Contains(value) &&
                            VisibleTexts(owner).Contains("Showing loaded files only.") :
                            list.ItemCount == 0 && VisibleTexts(owner).Contains("No matching files.") &&
                            !list.GetVisualDescendants().OfType<ListBoxItem>().Any(row => row.IsEffectivelyVisible && row.DataContext is not null)),
                        "actual file result list replaced previous query, visibly settled exact owned or empty result with no implicit selection");
                }
                catch (InvalidOperationException)
                {
                    Console.WriteLine($"native Go to file query failure: expected={value}; input={input.Text}; focus={input.IsFocused}; sourceReused={ReferenceEquals(list.ItemsSource, previous)}; count={list.ItemCount}; selected={list.SelectedIndex}; mounted={string.Join("|", list.GetVisualDescendants().OfType<ListBoxItem>().Where(row => row.IsEffectivelyVisible).Select(row => row.DataContext is { } item ? Label(item) : null))}; texts={string.Join("|", VisibleTexts(owner))}");
                    throw;
                }
                Console.WriteLine($"native Go to file query settled: {value}; result={(expectOwned ? "owned-mounted-unselected" : "absent-unselected")}; replaced prior list");
            }
            static bool MountedRow(ListBox list, object item) =>
                list.GetVisualDescendants().OfType<ListBoxItem>().Any(row => row.IsEffectivelyVisible &&
                    row.Bounds.Width > 0 && row.Bounds.Height > 0 && ReferenceEquals(row.DataContext, item));
            static void SelectAction(Window owner, ListBox list, object action)
            {
                var count = list.ItemCount;
                for (var i = 0; i <= count && !ReferenceEquals(list.SelectedItem, action); i++)
                    Press(owner, Key.Down, PhysicalKey.ArrowDown);
                WaitFor(() => ReferenceEquals(list.SelectedItem, action) && MountedRow(list, action), "physical keyboard traversal selects and mounts exact action");
            }
            static void Press(Window owner, Key key, PhysicalKey physical)
            {
                owner.KeyPress(key, RawInputModifiers.None, physical, null);
                if (owner.IsVisible) owner.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump(100);
            }
            static string? Label(object item) => item.GetType().GetProperty("Label")?.GetValue(item) as string;
        }
        finally
        {
            foreach (var childWindow in window.OwnedWindows.ToArray()) childWindow.Close();
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            setLanguage.Invoke(null, ["简体中文"]);
        }

        static T? Named<T>(Window owner, string name) where T : Control =>
            owner.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.Name == name);
        static IEnumerable<string> VisibleTexts(Control control) => control.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible).Select(text => text.Text is { Length: > 0 } content ? content : string.Concat(
                text.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text) ?? []));
    }
}
