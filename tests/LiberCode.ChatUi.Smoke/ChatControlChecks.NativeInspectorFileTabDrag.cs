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
    internal static void NativeInspectorFileTabDrag()
    {
        // Frozen 29d3740d2275b4e5. This witness covers the native Files strip;
        // the outer inspector Diff remains a distinct native surface.
        var fixture = Directory.CreateTempSubdirectory("libercode-native-file-tab-drag-");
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
            window.Activate();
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

            Require(HasOrder(kept, sameName, preview), "the visible strip initially matches the exact three owned file paths");
            Console.WriteLine("Native Files tab drag preflight: two distinct kept tabs and one exact selected temporary tab are mounted.");
            var previewOwner = workspace.ActiveInspectorFile;
            var previewContent = workspace.InspectorFileText;
            Drag(preview, preview);
            Require(HasOrder(kept, sameName, preview) && Tab(preview)?.Classes.Contains("preview") == true,
                "moving out and returning to the same tab does not promote a temporary tab");
            Drag(preview, sameName, after: true);
            Require(HasOrder(kept, sameName, preview) && Tab(preview)?.Classes.Contains("preview") == true,
                "dropping on a different adjacent tab at the same insertion slot does not promote");
            Drag(sameName, kept);
            var movedOther = HasOrder(sameName, kept, preview) && Tab(preview)?.Classes.Contains("preview") == true &&
                Tab(preview)?.Classes.Contains("selected") == true && ReferenceEquals(workspace.ActiveInspectorFile, previewOwner) &&
                workspace.InspectorFileText == previewContent;
            Drag(preview, sameName);
            Console.WriteLine("Native Files tab drag preflight: physical preview threshold and release completed.");
            Await(() => HasOrder(preview, sameName, kept) && Tab(preview)?.Classes.Contains("preview") == false &&
                ReferenceEquals(workspace.ActiveInspectorFile, previewOwner) && workspace.InspectorFileText == previewContent,
                "W1175 red: a physical slot change promotes the exact temporary file without reopening the active viewer");
            Require(movedOther, "physically moving a kept tab changes order without promoting the unmoved temporary tab");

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
            Console.WriteLine("Native Files tab drag accepted: exact reorder, no-op preservation, and moved-preview promotion.");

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

            bool HasOrder(params string[] paths)
            {
                if (!workspace.OpenFiles.Select(file => file.FullPath).SequenceEqual(paths) ||
                    !workspace.InspectorOpenFileTabs.Select(tab => tab.FullPath).SequenceEqual(paths)) return false;
                var tabs = paths.Select(Tab).ToArray();
                if (tabs.Any(tab => tab is null)) return false;
                var positions = tabs.Select(tab => tab!.TranslatePoint(default, window)?.X).ToArray();
                return positions.All(x => x is not null) &&
                    positions.Skip(1).Zip(positions).All(pair => pair.First > pair.Second);
            }

            void Drag(string from, string target, bool after = false)
            {
                var source = Tab(from)!;
                var destination = Tab(target)!;
                var start = Hit(source);
                var fraction = after ? .8 : .2;
                var drop = destination.TranslatePoint(new Point(Math.Max(3, destination.Bounds.Width * fraction), destination.Bounds.Height / 2),
                    window)!.Value;
                Require(window.InputHitTest(drop) is Visual hit &&
                    (ReferenceEquals(destination, hit) || destination.IsVisualAncestorOf(hit)),
                    "the physical destination is inside the exact intended tab, not a neighboring caption or scrollbar");
                var threshold = new Point(start.X + (drop.X < start.X ? -14 : 14), start.Y);
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(threshold, RawInputModifiers.LeftMouseButton);
                Pump(30);
                window.MouseMove(drop, RawInputModifiers.LeftMouseButton);
                window.MouseUp(drop, MouseButton.Left);
                Pump(120);
            }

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
