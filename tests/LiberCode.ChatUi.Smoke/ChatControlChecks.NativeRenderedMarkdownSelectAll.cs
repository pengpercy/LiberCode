using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeRenderedMarkdownSelectAll()
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string Project = "lc-native-markdown-cr";
        var text = "first\r\r# " + string.Concat(Enumerable.Repeat("x\r\r# ", 2000)) + "end";
        var root = Directory.CreateTempSubdirectory("lc-rendered-markdown-cr-");
        try
        {
            var checkout = root.CreateSubdirectory("checkout");
            var path = Path.Combine(checkout.FullName, "cr.md");
            var expected = new UTF8Encoding(false, true).GetBytes(text);
            File.WriteAllBytes(path, expected);
            Require(expected.Length == 10012 && text.Count(c => c == '\r') == 4002 && !text.Contains('\n'),
                "fixture is the exact frozen byte shape and has no added final newline");

            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "desktop.sqlite"));
            store.WriteSetting("project.location:" + Project, checkout.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(Project, "Fixture", "Read-only Markdown", Selection);
            var workspace = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", Hidden)!.Invoke(workspace.Settings, null);
            var panel = new RightPanelTabs { DataContext = workspace };
            var window = new Window { Width = 950, Height = 680, Content = panel, DataContext = workspace };
            window.Show();
            window.Activate();
            try
            {
                workspace.SelectInspectorTabCommand.Execute("Files");
                var tree = panel.FindControl<ItemsControl>("InspectorFileTreeRows")!;
                var viewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
                var eye = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
                var rows = panel.FindControl<ItemsControl>("InspectorReadOnlyMarkdownRows")!;
                var beforeHash = SHA256.HashData(expected);
                Button? file = null;
                WaitFor(() => (file = tree.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.IsEffectivelyVisible &&
                        button.DataContext is FileTreeNode { IsDirectory: false } node && node.FullPath == path &&
                        ReferenceEquals(button.Command, workspace.ActivateFileTreeNodeCommand))) is not null,
                    "the actual Files tree shows the exact selected checkout file");
                Click(window, file!);
                var sourceProperty = typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Require(sourceProperty is not null, "inspector exposes its mounted raw source to the fixture");
                WaitFor(() => workspace.ActiveInspectorFile?.FullPath == path && viewport.IsEffectivelyVisible &&
                    sourceProperty!.GetValue(workspace) is string opened && opened == text && !workspace.IsInspectorTextEditing,
                    "actual Files view owns the precise complete source with literal CRs and no editor");
                Require(PersistedUnchanged(), "initial read-only Files preflight leaves the raw file intact");
                Console.WriteLine("W1098 native preflight: exact selected cr.md, 10012 source bytes and 4002 literal CRs, no editor.");
                Require(eye.IsEffectivelyVisible && eye.IsEffectivelyEnabled,
                    "W1098 red: the exact CR-only notebook needs an owned virtual read-only render action.");

                Click(window, eye);
                WaitFor(() => rows.IsEffectivelyVisible && rows.ItemCount > 50,
                    "actual virtual read-only Markdown rows include the full file");
                FindTextBlock? heading = null;
                WaitFor(() => (heading = rows.GetVisualDescendants().OfType<FindTextBlock>().FirstOrDefault(block =>
                    block.IsEffectivelyVisible && block.FontSize == 18 && block.FontWeight == FontWeight.SemiBold &&
                    (block.Text ?? block.Inlines?.Text) == "x" && block.Bounds.Height > 0)) is not null,
                    "the first actual rendered H1 is physically present");
                ClickHeading(heading!);
                Require(heading!.IsFocused, "actual glyph pointer click on the heading grants keyboard focus");
                var clipboard = window.Clipboard!;
                clipboard.SetTextAsync("previous clipboard").GetAwaiter().GetResult();
                Press(Key.A, PhysicalKey.A, SelectionModifier());
                Press(Key.C, PhysicalKey.C, ClipboardModifier(Key.C));
                WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == text,
                    "real rendered Markdown selects and copies every literal CR and the virtual tail");
                Require(PersistedUnchanged() && workspace.ActiveInspectorFile?.FullPath == path &&
                    workspace.ActiveThread?.ThreadId == thread.ThreadId && !workspace.IsInspectorTextEditing,
                    "copy did not write, navigate or enter edit mode");
                Console.WriteLine("W1098 native Markdown whole-document copy: rendered H1 + primary select and copy preserves exact CR source and virtual tail.");

                void ClickHeading(FindTextBlock row)
                {
                    row.BringIntoView();
                    Point? owned = null;
                    WaitFor(() =>
                    {
                        var glyph = row.TextLayout.HitTestTextPosition(0);
                        var hint = new Point(glyph.X + row.Padding.Left + Math.Max(0.5, glyph.Width / 2),
                            glyph.Y + row.Padding.Top + Math.Max(1.0, glyph.Height / 2));
                        if (row.TranslatePoint(hint, window) is not { } target ||
                            window.InputHitTest(target) is not Visual hit ||
                            (!ReferenceEquals(row, hit) && !row.IsVisualAncestorOf(hit))) return false;
                        owned = target;
                        return true;
                    }, "the real H1 glyph is the native pointer target");
                    window.MouseMove(owned!.Value);
                    window.MouseDown(owned.Value, MouseButton.Left);
                    window.MouseUp(owned.Value, MouseButton.Left);
                    WaitFor(() => row.IsFocused, "the actual rendered heading acquired keyboard focus");
                }

                RawInputModifiers SelectionModifier()
                {
                    var mods = Application.Current?.PlatformSettings?.HotkeyConfiguration.SelectAll
                        .FirstOrDefault(key => key.Key == Key.A)?.KeyModifiers;
                    if (mods == KeyModifiers.Meta) return RawInputModifiers.Meta;
                    Require(mods == KeyModifiers.Control, "platform advertises a simple primary Select All gesture");
                    return RawInputModifiers.Control;
                }

                void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers)
                {
                    window.KeyPress(key, modifiers, physical, null);
                    window.KeyRelease(key, modifiers, physical, null);
                    Pump(70);
                }

                bool PersistedUnchanged() => SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(beforeHash);
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", Hidden)!.Invoke(workspace, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
