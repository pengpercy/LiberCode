using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesRevealSource()
    {
        // Frozen mobile-nitro fileTree.test.ts:62–65, using the exact vectors
        // and real local preview-to-tree routing through the title's menu.
        var fixture = Directory.CreateTempSubdirectory("libercode-native-files-reveal-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string draft = "Keep my unsent draft.";
        try
        {
            var checkout = fixture.CreateSubdirectory("workspace");
            var src = checkout.CreateSubdirectory("src");
            var auth = src.CreateSubdirectory("auth");
            var sibling = checkout.CreateSubdirectory("other");
            var external = fixture.CreateSubdirectory("linked-readonly");
            var nested = Path.Combine(auth.FullName, "login.ts");
            var sameName = Path.Combine(sibling.FullName, "login.ts");
            var linked = Path.Combine(external.FullName, "login.ts");
            var readme = Path.Combine(checkout.FullName, "README.md");
            File.WriteAllText(nested, "const exactNested = true;\n");
            File.WriteAllText(sameName, "const siblingOnly = true;\n");
            File.WriteAllText(linked, "const otherCheckout = true;\n");
            File.WriteAllText(readme, "# root\n");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "store.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:reveal-tree", checkout.FullName);
            store.WriteSetting(ProjectConfiguration.SettingKey("reveal-tree"), new ProjectConfiguration
            {
                Folders = [new TrackedProjectFolder(external.FullName, "External read-only fixture")]
            }.Serialize());
            var owner = store.CreateThread("reveal-tree", "Fixture", "Reveal source", Selection);
            workspace = new MainWindowViewModel(store) { ActiveThread = owner, IsRightPanelOpen = true, ComposerText = draft };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var panel = new RightPanelTabs { DataContext = workspace };
            var nestedChip = Chip(nested, "L1");
            var rootChip = Chip(readme, null);
            var linkedChip = Chip(linked, "L1");
            var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
            var chips = new StackPanel { Spacing = 7, Orientation = Avalonia.Layout.Orientation.Horizontal };
            chips.Children.Add(nestedChip);
            chips.Children.Add(rootChip);
            chips.Children.Add(linkedChip);
            body.Children.Add(chips);
            Grid.SetRow(panel, 1);
            body.Children.Add(panel);
            window = new Window { Width = 850, Height = 680, Content = body, DataContext = workspace };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Files");
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            Await(() => Row("src", true) is { IsExpanded: false } && Row("other", true) is { IsExpanded: false },
                "both real root directory rows initially mount collapsed");
            Require(!title.IsEffectivelyVisible && workspace.ActiveInspectorFile is null,
                "with no mounted source there is no active-file title or reveal action");

            // Same-name peer is already visible, but target branches start collapsed.
            Await(() => ButtonFor(Row("other", true)!) is not null, "the real initially collapsed sibling row is mounted");
            Click(window, ButtonFor(Row("other", true)!)!);
            Await(() => Row("other/login.ts", false) is not null && Row("src/auth", true) is null,
                "expanding the real unrelated folder shows its same-name leaf but does not expose the target");
            Open(nestedChip, nested);
            var firstTabs = workspace.OpenFiles.ToArray();
            Reveal();
            Await(() => !workspace.IsFileViewerVisible && Row("src", true) is { IsExpanded: true } &&
                Row("src/auth", true) is { IsExpanded: true } && Row("src/auth/login.ts", false) is { IsSelected: true } node &&
                node.FullPath == nested && ButtonFor(node) is { IsEffectivelyVisible: true },
                "the mounted Files tree expands exactly the nested ancestors and selects the correct file");
            Require(Row("other/login.ts", false) is { IsSelected: false } && Row("other", true) is { IsExpanded: true } &&
                workspace.OpenFiles.SequenceEqual(firstTabs), "revealing retains the unrelated open folder, source tabs, and exact identity");

            Open(rootChip, readme);
            var secondTabs = workspace.OpenFiles.ToArray();
            Reveal();
            Await(() => !workspace.IsFileViewerVisible && Row("README.md", false) is { IsSelected: true },
                "a root file reveals its own native row without any ancestor to expand");
            Require(workspace.OpenFiles.SequenceEqual(secondTabs) && Row("src/auth", true) is { IsExpanded: true } &&
                Row("other", true) is { IsExpanded: true }, "root reveal retains the former disclosure and open source tabs");

            Open(linkedChip, linked);
            var menu = OpenMenu();
            Require(menu.Items.OfType<MenuItem>().SingleOrDefault(i => i.Name == "RevealActiveInspectorFileInTree") is
                null or { IsEffectivelyVisible: false } or { IsEffectivelyEnabled: false },
                "the authorized linked read-only preview cannot reveal a file outside this workspace tree");
            menu.Close();
            Require(workspace.IsFileViewerVisible && workspace.ActiveInspectorFile?.FullPath == linked &&
                workspace.ComposerText == draft && workspace.ActiveThread?.ThreadId == owner.ThreadId &&
                store.GetThread(owner.ThreadId)!.Turns.Count == 0 &&
                File.ReadAllText(nested) == "const exactNested = true;\n" && File.ReadAllText(sameName) == "const siblingOnly = true;\n",
                "revealing never rewrites the draft, chosen thread, source bytes, or linked file");

            var helper = typeof(ProjectConfiguration).Assembly.GetType("LiberCode.Core.Preview.WorkspaceFileTreeReveal")
                ?.GetMethod("AncestorDirectories", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Require(helper is not null, "the actual native reveal has a testable ancestor-path projection");
            Require(Vector("src/auth/login.ts").SequenceEqual(["src", "src/auth"]) &&
                Vector("README.md").Count == 0 && Vector(null).Count == 0,
                "all three exact frozen ancestor path vectors match");

            IReadOnlyList<string> Vector(string? path) =>
                (IReadOnlyList<string>)helper!.Invoke(null, [path])!;

            FileTreeNode? Row(string relative, bool folder) => workspace.VisibleFileTreeNodes.SingleOrDefault(node =>
                node.IsDirectory == folder && node.RelativePath.Replace('\\', '/') == relative);

            Button? ButtonFor(FileTreeNode node) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, node) &&
                ReferenceEquals(button.Command, workspace.ActivateFileTreeNodeCommand));

            void Open(InlineFileChip chip, string target)
            {
                Click(window, (Button)chip.Content!);
                Await(() => workspace.IsFileViewerVisible && workspace.ActiveInspectorFile?.FullPath == target &&
                    title.IsEffectivelyVisible && title.Text == Path.GetFileName(target),
                    "the genuine mounted citation opens its exact authorized source");
            }

            ContextMenu OpenMenu()
            {
                Point? point = null;
                for (var x = 2; x < Math.Min(40, title.Bounds.Width); x += 2)
                {
                    if (title.TranslatePoint(new Point(x, title.Bounds.Height / 2), window) is not { } hit ||
                        !ReferenceEquals(window.InputHitTest(hit), title)) continue;
                    point = hit;
                    break;
                }
                Require(point is not null, "the mounted title has a real contextual hit target");
                window.MouseMove(point!.Value);
                window.MouseDown(point.Value, MouseButton.Right);
                window.MouseUp(point.Value, MouseButton.Right);
                Await(() => title.ContextMenu?.IsOpen == true, "the real title menu mounted");
                return title.ContextMenu!;
            }

            void Reveal()
            {
                var item = OpenMenu().Items.OfType<MenuItem>().SingleOrDefault(i => i.Name == "RevealActiveInspectorFileInTree");
                Require(item is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "W1023 red: the mounted source title menu must expose Reveal in Files tree for an authorized local source.");
                Require(item!.Focus(), "the owner-scoped reveal menu action accepts actual keyboard focus");
                var host = TopLevel.GetTopLevel(item)!;
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            }

            static InlineFileChip Chip(string path, string? line) => new()
            {
                File = new(Path.GetFileName(path), path, line, "", "")
            };
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            fixture.Delete(recursive: true);
        }

        static void Await(Func<bool> condition, string reason)
        {
            for (var i = 0; i < 150 && !condition(); i++) Pump(20);
            Require(condition(), reason);
        }
    }
}
