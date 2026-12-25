using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen RightPanelTabs.tsx:1016-1020,1547-1552. Native local Files
    // surface only: exact middle press/release, existing CloseFile command.
    internal static void NativeInspectorFileTabMiddleClose()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-file-tab-middle-close", draft = "Keep this conversation draft.";
        const string peerDraft = "Keep separate peer draft.";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("workspace");
        var nested = root.CreateSubdirectory("nested");
        var first = Path.Combine(root.FullName, "same.txt");
        var second = Path.Combine(nested.FullName, "same.txt");
        var third = Path.Combine(root.FullName, "active.txt");
        const string firstText = "first distinct same-name file";
        const string secondText = "second distinct same-name file";
        const string thirdText = "active original";
        const string dirtyText = "native dirty middle close";
        File.WriteAllText(first, firstText);
        File.WriteAllText(second, secondText);
        File.WriteAllText(third, thirdText);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root.FullName);
        var owner = store.CreateThread(project, "Fixture", "Middle close A", Selection);
        var peer = store.CreateThread(project, "Fixture", "Middle close B", Selection);
        store.WriteComposerDraft(owner.ThreadId, draft);
        store.WriteComposerDraft(peer.ThreadId, peerDraft);
        var vm = new MainWindowViewModel(store) { ActiveThread = owner, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var panel = new RightPanelTabs { DataContext = vm };
        InlineFileChip Chip(string path) => new() { File = new(Path.GetFileName(path), path, null, "", "") };
        var a = Chip(first); var b = Chip(second); var c = Chip(third);
        var chips = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12, Children = { a, b, c } };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { chips, panel } };
        Grid.SetRow(panel, 1);
        var window = new Window { Width = 920, Height = 760, DataContext = vm, Content = layout };
        try
        {
            window.Show(); window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            Open(a, first, firstText);
            Open(b, second, secondText);
            Open(c, third, thirdText);
            WaitFor(() => Order(first, second, third), "actual mounted local file tabs have both distinct same-name files and current third");
            var active = vm.ActiveInspectorFile;
            Require(active?.FullPath == third && Tab(third)!.Classes.Contains("selected") &&
                !Tab(first)!.Classes.Contains("selected") && !Tab(second)!.Classes.Contains("selected") &&
                ReferenceEquals(Tab(first)!.Tag, vm.OpenFiles[0]) && ReferenceEquals(Tab(second)!.Tag, vm.OpenFiles[1]) &&
                Equals(ToolTip.GetTip(Tab(first)!), first) && Equals(ToolTip.GetTip(Tab(second)!), second),
                "physical same-name tabs are distinct exact native file objects");
            var firstPoint = Hit(Tab(first)!);
            window.MouseMove(firstPoint); window.MouseDown(firstPoint, MouseButton.Middle);
            Pump(80);
            Require(Order(first, second, third) && ReferenceEquals(vm.ActiveInspectorFile, active),
                "middle press alone never closes or selects anything");
            window.MouseUp(firstPoint, MouseButton.Middle);
            Pump(160);
            Require(ReferenceEquals(vm.ActiveInspectorFile, active) && Displayed(thirdText) &&
                File.ReadAllText(third) == thirdText && Intact(owner.ThreadId),
                "physical middle gesture keeps current third content and both non-target owners intact");
            Console.WriteLine("native file middle close preflight: actual physical same-name inactive tab middle press/release, active third and all source/drafts unchanged");
            if (Order(first, second, third))
                throw new InvalidOperationException("native file middle close red: exact inactive same-name tab remains open after physical middle release");
            WaitFor(() => Order(second, third) && Tab(first) is null && Tab(third)!.Classes.Contains("selected"),
                "the exact inactive tab alone closes without selecting or reloading the active third");

            // Press/release on different real tabs, or leave the strip to
            // a real chip, cannot close either tab. Release without a press
            // is not an authorized close gesture.
            Middle(Tab(second)!, Tab(third)!);
            Require(Order(second, third) && ReferenceEquals(vm.ActiveInspectorFile, active), "cross-tab release refuses both tab closures");
            Middle(Tab(second)!, (Button)a.Content!);
            Require(Order(second, third) && ReferenceEquals(vm.ActiveInspectorFile, active), "release outside the tab strip refuses closure");
            var noPress = Hit(Tab(second)!);
            window.MouseUp(noPress, MouseButton.Middle);
            Pump(100);
            Require(Order(second, third), "unpaired middle release cannot close any mounted tab");

            Middle(Tab(third)!, Tab(third)!);
            WaitFor(() => Order(second) && vm.ActiveInspectorFile?.FullPath == second &&
                Displayed(secondText), "closing the active tab selects its existing predecessor and content");
            Open(c, third, thirdText);
            var edit = panel.FindControl<Button>("EditInspectorText")!;
            WaitFor(() => edit.IsEffectivelyVisible && edit.IsEffectivelyEnabled && vm.CanStartInspectorTextEdit,
                "the already admitted active local source offers actual native editing");
            ClickOwned(edit);
            var editor = panel.FindControl<TextBox>("InspectorTextEditor")!;
            WaitFor(() => editor.IsEffectivelyVisible && editor.Text == thirdText && vm.IsInspectorTextEditing,
                "the actual native editor restores the exact active source");
            var dirtyTarget = Hit(Tab(third)!);
            Require(editor.Focus(), "the native editor owns physical input");
            editor.SelectAll(); window.KeyTextInput(dirtyText); Pump(20);
            Require(editor.Text == dirtyText && vm.InspectorTextDraft == dirtyText &&
                File.ReadAllText(third) == thirdText && !vm.IsSavingInspectorText,
                "the real native unsaved edit is pending, before any existing save completes");
            var savedBeforeRemoval = false;
            void OnFilesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
            {
                if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove &&
                    args.OldItems?.OfType<InlineFileReference>().Any(file => file.FullPath == third) == true)
                    savedBeforeRemoval = File.ReadAllText(third) == dirtyText;
            }
            vm.OpenFiles.CollectionChanged += OnFilesChanged;
            try
            {
                window.MouseMove(dirtyTarget); window.MouseDown(dirtyTarget, MouseButton.Middle);
                window.MouseUp(dirtyTarget, MouseButton.Middle);
                WaitFor(() => Order(second) && vm.ActiveInspectorFile?.FullPath == second &&
                    File.ReadAllText(third) == dirtyText && !vm.IsInspectorTextEditing,
                    "actual middle close uses the existing save-before-close guard and then selects the predecessor");
            }
            finally { vm.OpenFiles.CollectionChanged -= OnFilesChanged; }
            Require(savedBeforeRemoval && File.ReadAllText(third) == dirtyText,
                "the exact native edit is already saved when the active file tab is removed");

            // A real conflicting external fixture edit must remain untouched.
            Open(c, third, dirtyText);
            ClickOwned(edit);
            WaitFor(() => editor.IsEffectivelyVisible && editor.Text == dirtyText && vm.IsInspectorTextEditing,
                "the recreated active owned source has a fresh real editor");
            const string pending = "unsaved after external conflict", external = "independent external revision";
            var conflictTarget = Hit(Tab(third)!);
            Require(editor.Focus(), "the current actual editor owns the new text");
            editor.SelectAll(); window.KeyTextInput(pending); Pump(20);
            File.WriteAllText(third, external);
            window.MouseMove(conflictTarget); window.MouseDown(conflictTarget, MouseButton.Middle);
            window.MouseUp(conflictTarget, MouseButton.Middle);
            // A conflict intentionally is not the dismissible generic I/O
            // failure flag. The real native status distinguishes the outcome.
            WaitFor(() => !vm.IsSavingInspectorText && !vm.HasInspectorTextSaveFailure &&
                (vm.InspectorTextSaveStatus is
                    "磁盘上的文件已变更，未覆盖。你的草稿仍在编辑器中。" or
                    "The file changed on disk and was not overwritten. Your draft is still in the editor.") &&
                editor.IsEffectivelyVisible && editor.Text == pending,
                "existing close-save conflict refuses the middle close and retains the native unsaved editor");
            Require(Order(second, third) && vm.ActiveInspectorFile?.FullPath == third &&
                File.ReadAllText(third) == external && Intact(owner.ThreadId),
                "failed middle close neither overwrites external revision nor removes either tab");
            ClickOwned(panel.FindControl<Button>("CancelInspectorTextEdit")!);
            WaitFor(() => !vm.IsInspectorTextEditing && Displayed(external),
                "explicit user cancel ends only the disposable conflict fixture draft");

            // Switch the real owner during an incomplete middle press. Its
            // late physical release must not close a new owner's same-name tab.
            var stalePoint = Hit(Tab(second)!);
            window.MouseMove(stalePoint); window.MouseDown(stalePoint, MouseButton.Middle);
            vm.SelectThreadCommand.Execute(peer);
            WaitFor(() => vm.ActiveThread?.ThreadId == peer.ThreadId && vm.OpenFiles.Count == 0,
                "real conversation navigation retires the old file-strip owner");
            // The Headless mouse harness routes overlapping middle/left
            // button chords to the wrong parent and emits no chip Click.
            // Use the actual public source-navigation command only for this
            // fresh peer setup while the old middle receipt is unresolved.
            // The late release below remains real physical input.
            Require(b.File is { } freshPeerFile && freshPeerFile.FullPath == second &&
                vm.OpenFileInRightPanelCommand.CanExecute(freshPeerFile),
                "fresh peer can use the actual ordinary source navigation command");
            vm.OpenFileInRightPanelCommand.Execute(b.File!);
            WaitFor(() => vm.IsFileViewerVisible && vm.ActiveInspectorFile?.FullPath == second &&
                Displayed(secondText) && Tab(second) is not null && Order(second),
                "actual command navigation mounts the exact new owner's same-name file and tab");
            var peerPoint = Hit(Tab(second)!);
            window.MouseMove(peerPoint, RawInputModifiers.MiddleMouseButton);
            window.MouseUp(peerPoint, MouseButton.Middle);
            Pump(150);
            Require(Order(second) && vm.ActiveInspectorFile?.FullPath == second && Displayed(secondText) &&
                File.ReadAllText(third) == external && Intact(peer.ThreadId),
                "late release after a real owner switch cannot close a fresh same-name tab");
            Console.WriteLine("native file middle close accepted: exact physical inactive and active close, cross/outside/unpaired/stale release refusal, native dirty save and conflict guard");

            // InspectorFileText is the native line-numbered projection;
            // verify it and the exact corresponding single source row.
            bool Displayed(string text) => vm.InspectorFileText == "   1  " + text &&
                vm.InspectorFileLines is [{ Number: 1, Text: var literal }] && literal == text;
            bool Intact(string current) => vm.ActiveThread?.ThreadId == current &&
                File.ReadAllText(first) == firstText && File.ReadAllText(second) == secondText &&
                store.ReadComposerDraft(owner.ThreadId) == draft && store.ReadComposerDraft(peer.ThreadId) == peerDraft &&
                store.GetThread(owner.ThreadId)!.Turns.Count == 0 && store.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerQueue().Count == 0;
            Button? Tab(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("inspector-file-tab") &&
                button.Tag is InlineFileReference file && file.FullPath == path);
            bool Order(params string[] paths) => vm.OpenFiles.Select(file => file.FullPath).SequenceEqual(paths) &&
                vm.InspectorOpenFileTabs.Select(tab => tab.FullPath).SequenceEqual(paths) &&
                paths.All(path => Tab(path) is not null);
            void Open(InlineFileChip chip, string path, string text)
            {
                ClickOwned((Button)chip.Content!);
                WaitFor(() => vm.IsFileViewerVisible && vm.ActiveInspectorFile?.FullPath == path &&
                    Displayed(text) && Tab(path) is not null, "physical source chip opens the exact native file and tab");
            }
            Point Hit(Button button)
            {
                button.BringIntoView();
                Point point = default;
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.Bounds is { Width: > 0, Height: > 0 } &&
                    window.InputHitTest(point = Center(button, window)) is Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)),
                    "the actual mounted native button owns the physical pointer");
                return point;
            }
            void ClickOwned(Button button)
            {
                var point = Hit(button);
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                Pump(100);
            }
            void Middle(Button from, Button to)
            {
                var start = Hit(from); var end = Hit(to);
                window.MouseMove(start); window.MouseDown(start, MouseButton.Middle);
                if (start != end) window.MouseMove(end, RawInputModifiers.MiddleMouseButton);
                window.MouseUp(end, MouseButton.Middle);
                Pump(140);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
