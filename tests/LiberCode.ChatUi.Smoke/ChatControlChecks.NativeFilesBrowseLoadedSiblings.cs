using System.Reflection;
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
    internal static void NativeFilesBrowseLoadedSiblings()
    {
        // Frozen 82a2ce8342bda997. The initial dropdown must only show the
        // immediate children of src, despite both similar-prefix and nested rows.
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("workspace");
        var src = checkout.CreateSubdirectory("src");
        var lib = src.CreateSubdirectory("lib");
        var old = checkout.CreateSubdirectory("src-old");
        var index = Path.Combine(src.FullName, "index.ts");
        var nested = Path.Combine(lib.FullName, "file2.ts");
        var peer = Path.Combine(old.FullName, "index.ts");
        const string indexText = "const exactSource = true;\n";
        const string nestedText = "const exactNestedFile = true;\n";
        const string peerText = "const similarlyPrefixedPeer = true;\n";
        const string draft = "Keep this unsent draft.";
        File.WriteAllText(Path.Combine(checkout.FullName, "README.md"), "# outside src\n");
        File.WriteAllText(index, indexText);
        File.WriteAllText(nested, nestedText);
        File.WriteAllText(Path.Combine(lib.FullName, "file10.ts"), "const ten = true;\n");
        File.WriteAllText(peer, peerText);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        const string project = "native-files-browse-loaded-siblings";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var first = store.CreateThread(project, "Fixture", "Browse owned source", Selection);
        var second = store.CreateThread(project, "Fixture", "Different visible owner", Selection);
        store.WriteComposerDraft(first.ThreadId, draft);
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var workspace = new MainWindowViewModel(store) { ActiveThread = first, IsRightPanelOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
        var panel = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 930, Height = 750, Content = panel, DataContext = workspace };
        window.Show();
        window.Activate();
        try
        {
            workspace.SelectInspectorTabCommand.Execute("Files");
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            ActivateRow("src");
            ActivateRow("src/lib");
            ActivateRow("src-old");
            Require(Row("src/lib/file2.ts") is not null && Row("src/lib/file10.ts") is not null &&
                Row("src-old/index.ts") is not null && Row("README.md") is not null,
                "the loaded local tree includes the exact deep, similarly prefixed and root decoys before opening any file");
            ActivateRow("src/index.ts");
            Await(() => workspace.IsFileViewerVisible && workspace.ActiveInspectorFile?.FullPath == index &&
                workspace.InspectorFileText.Contains("exactSource", StringComparison.Ordinal),
                "the original Files row opens the exact loaded src/index.ts and displays its own contents");

            var menu = OpenMenu();
            Require(menu.Items.OfType<MenuItem>().Any(item => item.IsEffectivelyVisible &&
                item.Name == "RevealActiveInspectorFileInTree"),
                "the actual native preview title menu and its previous reveal action are mounted");
            Console.WriteLine("W1150 native preflight: exact local Files preview and existing title menu mounted with loaded peers.");
            var siblings = BrowseEntry(menu);
            Require(siblings is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "W1150 red: mounted local Files preview title must offer its owned loaded folder contents.");
            OpenSubmenu(siblings!);
            var rows = siblings!.Items.OfType<MenuItem>().ToArray();
            Require(rows.Select(PathOf).SequenceEqual(["src/lib", "src/index.ts"]) &&
                rows[0].Tag is FileTreeNode { IsDirectory: true } && rows[1].Tag is FileTreeNode { IsDirectory: false } &&
                rows.All(item => item.IsEffectivelyVisible),
                "actual submenu lists lib then index.ts, excluding src-old and lib grandchildren at this level");

            OpenSubmenu(rows[0]);
            var nestedRows = rows[0].Items.OfType<MenuItem>().ToArray();
            Require(nestedRows.Select(PathOf).SequenceEqual(["src/lib/file2.ts", "src/lib/file10.ts"]) &&
                nestedRows.All(item => item.IsEffectivelyVisible),
                "the already loaded lib submenu exposes its own direct children in natural order");
            ActivateMenuItem(nestedRows[0]);
            Await(() => workspace.IsFileViewerVisible && workspace.ActiveInspectorFile?.FullPath == nested &&
                workspace.InspectorFileText.Contains("exactNestedFile", StringComparison.Ordinal),
                "real menu action opens the exact chosen loaded node, not a different name or a hidden path");
            Require(!workspace.InspectorFileText.Contains("similarlyPrefixedPeer", StringComparison.Ordinal),
                "selected file does not expose the prefix collision's contents");

            // The old menu is actually open from the first visit when the
            // workspace owner changes. No stale UI event can select its item.
            menu = OpenMenu();
            var stale = BrowseEntry(menu)!;
            OpenSubmenu(stale);
            var mountedStale = stale.Items.OfType<MenuItem>().Single(item => PathOf(item) == "src/lib/file10.ts");
            Require(mountedStale.IsEffectivelyVisible, "the first-visit menu item really mounts before switching owner");
            workspace.ActiveThread = second;
            Await(() => workspace.ActiveThread?.ThreadId == second.ThreadId && !menu.IsOpen,
                "switching the current conversation retires the actually open stale menu");
            var newOwnerFile = workspace.ActiveInspectorFile;
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(160);
            Require(ReferenceEquals(workspace.ActiveInspectorFile, newOwnerFile) && !menu.IsOpen &&
                store.ReadComposerDraft(first.ThreadId) == draft && store.ReadComposerQueue().Count == 0 &&
                store.GetThread(first.ThreadId)!.Turns.Count == 0 && store.GetThread(second.ThreadId)!.Turns.Count == 0 &&
                File.ReadAllText(index) == indexText && File.ReadAllText(nested) == nestedText &&
                File.ReadAllText(peer) == peerText,
                "stale menu cannot navigate and menu browsing changes no arbitrary file, draft or queue");
            Console.WriteLine("W1150 native loaded siblings: exact direct child order, owned nested selection and retired owner.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
        }

        static string? PathOf(MenuItem item) => (item.Tag as FileTreeNode)?.RelativePath.Replace('\\', '/');
        static MenuItem? BrowseEntry(ContextMenu menu) => menu.Items.OfType<MenuItem>()
            .SingleOrDefault(item => item.Name == "BrowseInspectorSiblingFiles");
        static void OpenSubmenu(MenuItem item)
        {
            Require(item.IsEffectivelyVisible && item.IsEffectivelyEnabled && item.Focus(),
                "the real visible folder menu item takes focus");
            var host = TopLevel.GetTopLevel(item)!;
            host.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            host.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            Await(() => item.IsSubMenuOpen, "actual Right key opens the owned folder submenu");
        }

        static void ActivateMenuItem(MenuItem item)
        {
            Require(item.IsEffectivelyVisible && item.Focus(), "the exact mounted menu file row takes focus");
            var host = TopLevel.GetTopLevel(item)!;
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        }

        FileTreeNode? Row(string path) => workspace.VisibleFileTreeNodes.SingleOrDefault(row =>
            row.RelativePath.Replace('\\', '/') == path);

        void ActivateRow(string path)
        {
            Button? ButtonFor() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.DataContext is FileTreeNode node && ReferenceEquals(node, Row(path)) &&
                ReferenceEquals(button.Command, workspace.ActivateFileTreeNodeCommand));
            Await(() => ButtonFor() is not null, "the actual Files row is mounted: " + path);
            var button = ButtonFor()!;
            button.BringIntoView();
            Pump(75);
            Require(window.InputHitTest(Center(button, window)) is Visual hit &&
                (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)), "the mounted Files row owns its physical click");
            Click(window, button);
            if (Row(path) is { IsDirectory: true } folder)
                Await(() => folder.IsExpanded && !folder.IsDirectoryLoading &&
                    workspace.VisibleFileTreeNodes.Any(child => child.Depth == folder.Depth + 1 &&
                        Path.GetDirectoryName(child.FullPath) == folder.FullPath),
                    "the ordinary Files listing completed for " + path);
        }

        ContextMenu OpenMenu()
        {
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            Point? point = null;
            for (var x = 2; x < Math.Min(45, title.Bounds.Width); x += 2)
            {
                if (title.TranslatePoint(new Point(x, title.Bounds.Height / 2), window) is not { } hit ||
                    !ReferenceEquals(window.InputHitTest(hit), title)) continue;
                point = hit;
                break;
            }
            Require(point is not null, "the mounted Files title has its actual contextual hit target");
            window.MouseMove(point!.Value);
            window.MouseDown(point.Value, MouseButton.Right);
            window.MouseUp(point.Value, MouseButton.Right);
            Await(() => title.ContextMenu?.IsOpen == true, "physical title click opens the genuine native context menu");
            return title.ContextMenu!;
        }

        static void Await(Func<bool> condition, string reason)
        {
            for (var attempt = 0; attempt < 150 && !condition(); ++attempt) Pump(20);
            Require(condition(), reason);
        }
    }
}
