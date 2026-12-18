using System.Reflection;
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
    internal static void NativePaletteModeReplacement()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string alpha = "alpha", beta = "beta";
        const string draft = "Keep the original conversation draft.";
        const string betaDraft = "Independent beta draft.";
        const string knownName = "loaded-owned.txt", lateName = "late-not-in-tree.txt";
        const string knownText = "The exact owned Files content.";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory(alpha);
        var peerCheckout = fixture.Root.CreateSubdirectory(beta);
        var child = checkout.CreateSubdirectory("child");
        File.WriteAllText(Path.Combine(child.FullName, knownName), knownText);
        File.WriteAllText(Path.Combine(peerCheckout.FullName, "peer-only.txt"), "Outside the active checkout.");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "palette.db"));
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
        var window = new MainWindow { Width = 1250, Height = 820, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var start = sidebar.FindControl<Button>("NewConversationButton")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            vm.SelectInspectorTabCommand.Execute("Files");
            Button? FolderButton() => inspector.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                button.IsEffectivelyVisible && button.DataContext is FileTreeNode { IsDirectory: true, RelativePath: "child" } &&
                ReferenceEquals(button.Command, vm.ActivateFileTreeNodeCommand));
            WaitFor(() => FolderButton() is not null && start.IsEffectivelyEnabled && editor.Text == draft,
                "the actual Files tree and untouched original editor are mounted");
            Click(window, FolderButton()!);
            WaitFor(() => vm.VisibleFileTreeNodes.Any(node => node.Name == knownName), "actual Files loads the owned child once");
            var loaded = vm.VisibleFileTreeNodes.ToArray();
            File.WriteAllText(Path.Combine(child.FullName, lateName), "Should not be discovered by the palette.");
            Require(!vm.VisibleFileTreeNodes.Any(node => node.Name == lateName), "late sentinel is absent from the loaded tree");
            var locations = store.ReadProjectLocations().OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
            var openFile = vm.ActiveInspectorFile;
            var initialRoute = vm.ActiveRightPanelTab;
            var initialFiles = vm.OpenFiles.ToArray();
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

            var popup = OpenNew();
            var query = Named<TextBox>(popup, "PaletteSearchBox")!;
            var results = Named<ListBox>(popup, "PaletteResults")!;
            popup.KeyTextInput(beta);
            WaitFor(() => query.Text == beta && VisibleTexts(results).Contains(beta) && !VisibleTexts(results).Contains(alpha),
                "the active direct New Conversation picker really owns the typed beta search");
            Unchanged();
            Console.WriteLine("W1157 native preflight: real New Conversation project picker is mounted and filtering beta with loaded Files untouched.");
            Chord(popup);
            WaitFor(() => Named<Button>(popup, "PaletteAddProjectMode") is { IsEffectivelyVisible: true } &&
                query.IsFocused && string.IsNullOrEmpty(query.Text) && VisibleTexts(results).Contains(knownName),
                "W1157 red: Mod+P must replace the active New Conversation picker with loaded Files in the same popup.");
            Require(ReferenceEquals(Popup(), popup) && results.SelectedIndex == -1 &&
                !VisibleTexts(results).Contains(lateName) && !VisibleTexts(results).Contains("peer-only.txt"),
                "replacement stays in the same modal and uses only its committed loaded local tree with no implicit selection");
            Enter(popup);
            Require(ReferenceEquals(Popup(), popup) && results.SelectedIndex == -1, "late Enter cannot choose the old project or auto-select a file");
            popup.KeyTextInput("no-matching-path");
            WaitFor(() => query.Text == "no-matching-path" && results.ItemCount == 0 && results.SelectedIndex == -1,
                "an unmatched typed query invalidates the previous file rows");
            Enter(popup);
            Require(ReferenceEquals(Popup(), popup), "Enter cannot invoke a stale or unmatched file row");
            Unchanged();

            Click(popup, Named<Button>(popup, "PaletteAddProjectMode")!);
            var local = WaitControl<Button>(popup, "PaletteLocalProject");
            Require(window.OwnedWindows.Count(owner => owner.IsVisible) == 1 && window.OwnedWindows.Contains(popup) &&
                popup.IsVisible && !query.IsEffectivelyVisible && !results.IsEffectivelyVisible,
                "the real Add Project action replaces Files without closing the current palette or exposing its old rows");
            Click(popup, local);
            var input = WaitControl<TextBox>(popup, "PaletteLocalProjectPath");
            var submit = WaitControl<Button>(popup, "PaletteSubmitLocalProject");
            WaitFor(() => input.IsFocused && submit.IsEffectivelyVisible, "the real add-local form and action mount with focus");
            popup.KeyTextInput(peerCheckout.FullName);
            WaitFor(() => input.Text == peerCheckout.FullName, "actual text input reaches the owned Add Local form");
            Unchanged();
            Escape(popup);
            WaitFor(() => Popup() is null && window.IsActive, "canceling the replacement Add intent closes its same modal");
            Unchanged();

            popup = OpenNew();
            Chord(popup);
            query = Named<TextBox>(popup, "PaletteSearchBox")!;
            results = Named<ListBox>(popup, "PaletteResults")!;
            WaitFor(() => query.IsFocused && VisibleTexts(results).Contains(knownName),
                "a fresh file session still uses the original loaded rows");
            popup.KeyTextInput(knownName);
            WaitFor(() => query.Text == knownName && results.ItemCount == 1 && results.SelectedIndex == -1,
                "typing a matching name still does not select a row");
            Enter(popup);
            Require(ReferenceEquals(Popup(), popup), "an exact query is not an implicit file selection");
            Unchanged();
            popup.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            popup.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            WaitFor(() => results.SelectedIndex == 0, "one deliberate down key selects the owned row");
            Enter(popup);
            WaitFor(() => Popup() is null && vm.ActiveInspectorFile?.FullPath == Path.Combine(child.FullName, knownName) &&
                vm.InspectorFileText.Contains(knownText, StringComparison.Ordinal),
                "only actual selection opens the source through the real local Files preview");
            Require(vm.ActiveThread?.ThreadId == active.ThreadId && store.ReadComposerDraft(active.ThreadId) == draft &&
                store.ReadProjectComposerDraft(beta)?.Body == betaDraft && store.ReadComposerQueue().Count == 0 &&
                store.ListThreads().All(thread => thread.Turns.Count == 0),
                "selection reads the expected file and creates no threads, messages, queue items or draft changes");
            Console.WriteLine("W1157 native palette: same popup replaces New In, loaded Files and Add Local; blank and stale rows inert, deliberate selection opens one owned file.");

            Window OpenNew()
            {
                Click(window, start);
                Window? owner = null;
                WaitFor(() => (owner = Popup()) is not null && Named<TextBox>(owner, "PaletteSearchBox") is { IsFocused: true } &&
                    Named<ListBox>(owner, "PaletteResults") is { ItemCount: 2 }, "actual sidebar opens its two-project native picker");
                return owner!;
            }
            Window? Popup() => window.OwnedWindows.SingleOrDefault(childWindow => childWindow.IsVisible &&
                Named<TextBox>(childWindow, "PaletteSearchBox") is not null);
            void Chord(Window owner)
            {
                owner.KeyPress(Key.P, primary, PhysicalKey.P, "p");
                if (owner.IsVisible) owner.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
            }
            static void Enter(Window owner)
            {
                owner.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                if (owner.IsVisible) owner.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump(100);
            }
            static void Escape(Window owner)
            {
                owner.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                if (owner.IsVisible) owner.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            }
            void Unchanged() => Require(vm.ActiveThread?.ThreadId == active.ThreadId && !vm.IsProjectDraftOpen &&
                !vm.IsAddProjectOpen && vm.ActiveRightPanelTab == initialRoute && editor.Text == draft &&
                ReferenceEquals(vm.ActiveInspectorFile, openFile) && vm.OpenFiles.SequenceEqual(initialFiles) &&
                vm.VisibleFileTreeNodes.SequenceEqual(loaded) && store.ReadComposerDraft(active.ThreadId) == draft &&
                store.ReadProjectComposerDraft(beta)?.Body == betaDraft && store.ReadComposerQueue().Count == 0 &&
                store.ListThreads().Count == 2 && store.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                store.ReadProjectLocations().OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(locations),
                "noncommitted palette interactions preserve exact workspace, Files rows, selection and durable drafts");
        }
        finally
        {
            foreach (var childWindow in window.OwnedWindows.ToArray()) childWindow.Close();
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static T? Named<T>(Window owner, string name) where T : Control =>
            owner.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.Name == name);
        static T WaitControl<T>(Window owner, string name) where T : Control
        {
            T? control = null;
            WaitFor(() => (control = Named<T>(owner, name)) is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "the real palette control is mounted: " + name);
            return control!;
        }
        static IEnumerable<string> VisibleTexts(Control control) => control.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible).Select(text => text.Text is { Length: > 0 } content ? content : string.Concat(
                text.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text) ?? []));
    }
}
