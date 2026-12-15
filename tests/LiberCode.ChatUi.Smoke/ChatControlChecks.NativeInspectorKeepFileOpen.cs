using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorKeepFileOpen()
    {
        // Frozen RightPanelTabs.browser.test.tsx:176–229; in the native
        // pane, only an explicit Files-row menu creates a temporary tab.
        var fixture = Directory.CreateTempSubdirectory("libercode-native-keep-file-open-");
        MainWindowViewModel? vm = null;
        Window? window = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string draft = "Keep the unsent conversation draft.";
        try
        {
            var root = fixture.CreateSubdirectory("workspace").FullName;
            var kept = Write("kept.ts", "knownKept");
            Directory.CreateDirectory(Path.Combine(root, "nested"));
            var sameName = Write(Path.Combine("nested", "kept.ts"), "otherKept");
            var preview = Write("preview.ts", "promoteMe");
            var next = Write("later.ts", "temporaryLater");
            var final = Write("after.ts", "temporaryAfter");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "store.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:keep-file-open", root);
            var owner = store.CreateThread("keep-file-open", "Fixture", "Keep file open", Selection);
            var workspace = vm = new MainWindowViewModel(store) { ActiveThread = owner, IsRightPanelOpen = true, ComposerText = draft };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var inspector = new RightPanelTabs { DataContext = workspace };
            var chip = new InlineFileChip { File = new("kept.ts", kept, null, "", "") };
            var sameNameChip = new InlineFileChip { File = new("kept.ts", sameName, null, "", "") };
            var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
            var chips = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            chips.Children.Add(chip);
            chips.Children.Add(sameNameChip);
            layout.Children.Add(chips);
            Grid.SetRow(inspector, 1);
            layout.Children.Add(inspector);
            window = new Window { Width = 850, Height = 680, DataContext = workspace, Content = layout };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Files");

            Await(() => TreeButton(preview) is not null, "the actual authorized Files tree mounts before opening any file");
            var couldReopenBefore = workspace.CanReopenClosedInspectorTab;
            Press((Button)chip.Content!);
            Await(() => workspace.IsFileViewerVisible && workspace.ActiveInspectorFile?.FullPath == kept &&
                workspace.InspectorFileText.Contains("knownKept", StringComparison.Ordinal),
                "the actual inline source action opens the independently kept source");
            Require(Tab(kept) is not null,
                "W1026 red: Files must mount real source file tabs before it can offer Keep open.");
            Press((Button)sameNameChip.Content!);
            Await(() => workspace.ActiveInspectorFile?.FullPath == sameName &&
                workspace.InspectorFileText.Contains("otherKept", StringComparison.Ordinal) &&
                Tab(kept) is not null && Tab(sameName) is not null,
                "two actual kept tabs with identical captions preserve separate file identities");
            Require(Equals(ToolTip.GetTip(Tab(kept)!), kept) && Equals(ToolTip.GetTip(Tab(sameName)!), sameName) &&
                AutomationProperties.GetName(Tab(kept)!)?.Contains(kept, StringComparison.Ordinal) == true &&
                AutomationProperties.GetName(Tab(sameName)!)?.Contains(sameName, StringComparison.Ordinal) == true &&
                Tab(sameName)!.Classes.Contains("selected") && !Tab(kept)!.Classes.Contains("selected"),
                "same-name tabs expose distinct exact paths as tooltips and accessible names; only the real active tab is selected");
            BackToTree();
            OpenPreview(preview, "promoteMe");
            Await(() => Tab(preview) is { } temporaryTab && temporaryTab.Classes.Contains("selected") &&
                temporaryTab.Classes.Contains("preview") && Tab(kept) is { } keptTab &&
                !keptTab.Classes.Contains("preview") && !keptTab.Classes.Contains("selected"),
                "native tab style distinguishes the selected temporary tab from the existing kept tab");

            // The frozen test asserts omission on an independently kept file,
            // then the exact action target on the temporary file.
            var keptMenu = OpenMenu(Tab(kept)!);
            Omitted(keptMenu, "the independently kept file tab's real context menu does not offer Keep open");
            keptMenu.Close();
            Pump(60);
            var previewMenu = OpenMenu(Tab(preview)!);
            var keep = previewMenu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "KeepInspectorFileOpen");
            Require(keep is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
                keep.Header is "Keep open" or "保持打开",
                "the temporary file's real tab context menu offers the named Keep open action");
            PressMenu(keep!);
            Await(() => !previewMenu.IsOpen && workspace.ActiveInspectorFile?.FullPath == preview &&
                workspace.OpenFiles.Count == 3 && Tab(preview) is { } activeKept && activeKept.Classes.Contains("selected") &&
                !activeKept.Classes.Contains("preview") &&
                workspace.InspectorFileText.Contains("promoteMe", StringComparison.Ordinal),
                "Keep open retains the same file, content and native selection without making another tab");
            var promotedMenu = OpenMenu(Tab(preview)!);
            Omitted(promotedMenu, "the same mounted tab omits Keep open after being kept");
            promotedMenu.Close();
            Pump(60);

            // Adjacent behavior: later previews replace only the temporary holder.
            BackToTree();
            OpenPreview(next, "temporaryLater");
            BackToTree();
            OpenPreview(final, "temporaryAfter");
            Await(() => Tab(final) is not null && Tab(next) is null &&
                Tab(preview) is not null && Tab(kept) is not null && Tab(sameName) is not null && workspace.OpenFiles.Count == 4,
                "a later real preview replaces only the temporary row and never either kept file");
            Press(Tab(preview)!);
            Await(() => workspace.ActiveInspectorFile?.FullPath == preview && workspace.InspectorFileText.Contains("promoteMe", StringComparison.Ordinal),
                "the kept source still opens its own saved bytes after temporary replacement");
            Require(workspace.CanReopenClosedInspectorTab == couldReopenBefore &&
                workspace.ComposerText == draft && workspace.ActiveThread?.ThreadId == owner.ThreadId &&
                store.GetThread(owner.ThreadId)!.Turns.Count == 0 &&
                File.ReadAllText(kept) == "// knownKept\n" && File.ReadAllText(sameName) == "// otherKept\n" &&
                File.ReadAllText(preview) == "// promoteMe\n" &&
                File.ReadAllText(next) == "// temporaryLater\n" && File.ReadAllText(final) == "// temporaryAfter\n",
                "temporary replacement does not add closed history, send the draft or modify source bytes");

            string Write(string relative, string marker)
            {
                var path = Path.Combine(root, relative);
                File.WriteAllText(path, $"// {marker}\n");
                return path;
            }

            Button? Tab(string path) => inspector.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("inspector-file-tab") &&
                button.Tag is InlineFileReference file && file.FullPath == path &&
                button.GetVisualDescendants().OfType<TextBlock>().Any(caption => caption.IsEffectivelyVisible &&
                    caption.Classes.Contains("inspector-file-tab-caption") && caption.Text == Path.GetFileName(path)));

            Button? TreeButton(string path) => inspector.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                button.DataContext is FileTreeNode { IsDirectory: false } node && node.FullPath == path);

            void BackToTree()
            {
                var back = inspector.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.BackToInspectorFileTreeCommand));
                Press(back);
                Await(() => workspace.IsFileTreeVisible && !workspace.IsFileViewerVisible,
                    "the existing mounted Files back button returns to the source tree");
            }

            void OpenPreview(string path, string marker)
            {
                Await(() => TreeButton(path) is not null, "the exact desired source row is mounted");
                var menu = OpenMenu(TreeButton(path)!);
                var item = menu.Items.OfType<MenuItem>().SingleOrDefault(value => value.Name == "OpenInspectorFileAsPreview");
                Require(item is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "the native Files row offers its explicit temporary preview action");
                PressMenu(item!);
                Await(() => !menu.IsOpen && workspace.IsFileViewerVisible && workspace.ActiveInspectorFile?.FullPath == path &&
                    workspace.InspectorFileText.Contains(marker, StringComparison.Ordinal), "the actual preview command opens the exact source path");
            }

            ContextMenu OpenMenu(Button button)
            {
                var point = Hit(button);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                Await(() => button.ContextMenu?.IsOpen == true, "the actual pointer context menu opens for the exact target");
                return button.ContextMenu!;
            }

            static void Omitted(ContextMenu menu, string reason) =>
                Require(!menu.Items.OfType<MenuItem>().Any(item =>
                    item.Name == "KeepInspectorFileOpen" && item.IsEffectivelyVisible), reason);

            static void PressMenu(MenuItem item)
            {
                Require(item.Focus() && item.IsFocused, "the actual menu action receives keyboard focus");
                var popup = TopLevel.GetTopLevel(item)!;
                popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                popup.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            }

            Point Hit(Button button)
            {
                Point point = default;
                Await(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 &&
                    window.InputHitTest(point = Center(button, window)) is Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "the actual button owns its pointer hit point");
                return point;
            }

            void Press(Button button)
            {
                Hit(button);
                Click(window, button);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            fixture.Delete(recursive: true);
        }

        static void Await(Func<bool> condition, string reason)
        {
            for (var i = 0; i < 150 && !condition(); i++) Pump(20);
            Require(condition(), reason);
        }
    }
}
