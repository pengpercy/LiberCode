using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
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
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLargeFilesMarkdownListBidi()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-virtual-markdown-list-bidi";
        const string heading = "للنمو والتقوية";
        const string firstTail = "، Haarserum 100 مل، 14,95 €. سيروم مخصص للشعر الطويل بالكافيين، أغلى واحد في القائمة.";
        const string secondTail = "، زيت إكليل الجبل للفروة والشعر، موجه للشعر اللي بيخف.";
        const string first = "Plantur" + firstTail;
        const string second = "Bali Curls" + secondTail;
        const string english = "English list stays left to right";
        const string taskProse = "npm تشغيل الأوامر من المجلد الرئيسي";
        const string code = "const a = 'مرحبا';";
        const string tail = "Exact unmounted tail beyond the sampled source";
        var source = "## " + heading + "\r\n\r\n- **Plantur**" + firstTail + "\r\n- **Bali Curls**" + secondTail +
            "\r\n\r\n- " + english + "\n\n- [ ] " + taskProse + " \u0060npm --version\u0060\n\n" +
            "\u0060\u0060\u0060js\n" + code + "\n\u0060\u0060\u0060\n\n" +
            string.Concat(Enumerable.Repeat(new string('é', 120) + "\r\n\r\n", 900)) + tail;
        var utf8 = new UTF8Encoding(false, true);
        var exact = utf8.GetBytes(source);
        // Exceed the small renderer's limits without bypassing the complete-copy byte ceiling.
        Require(source.Length > 64 * 1024 && source.Count(c => c == '\n') > 512 &&
            exact.Length <= PreviewTextDecoder.MaximumBytes && !source.EndsWith('\n'),
            "An original mixed-newline file exceeds the small renderer but fits the existing byte-based copy limit.");
        var root = Directory.CreateTempSubdirectory("lc-virtual-files-list-bidi-");
        try
        {
            var checkout = root.CreateSubdirectory("checkout");
            var path = Path.Combine(checkout.FullName, "long-mixed.md");
            File.WriteAllBytes(path, exact);
            var database = Path.Combine(root.FullName, "desktop.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            store.WriteSetting("project.location:" + project, checkout.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Read-only RTL Files", Selection);
            var workspace = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var writes = 0;
            Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = (_, _, _) =>
            {
                Interlocked.Increment(ref writes);
                return Task.FromResult(WorkspaceTextSaveOutcome.Unavailable);
            };
            typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(workspace, writer);
            var panel = new RightPanelTabs { DataContext = workspace };
            var window = new Window { Width = 1110, Height = 765, Content = panel, DataContext = workspace,
                FlowDirection = FlowDirection.LeftToRight };
            try
            {
                window.Show();
                window.Activate();
                workspace.SelectInspectorTabCommand.Execute("Files");
                var tree = panel.FindControl<ItemsControl>("InspectorFileTreeRows")!;
                var eye = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
                var smallHost = panel.FindControl<Border>("InspectorMarkdownHost")!;
                var editor = panel.FindControl<TextBox>("InspectorTextEditor")!;
                var sourceViewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
                var rows = panel.FindControl<ItemsControl>("InspectorReadOnlyMarkdownRows")!;
                var viewport = panel.FindControl<ScrollViewer>("InspectorReadOnlyMarkdownViewport")!;
                Button? file = null;
                WaitFor(() => (file = tree.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.DataContext is FileTreeNode { IsDirectory: false } item &&
                    item.FullPath == path && ReferenceEquals(button.Command, workspace.ActivateFileTreeNodeCommand))) is not null,
                    "The actual Files tree exposes the exact owned long Markdown file.");
                Click(window, file!);
                var raw = typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden)!;
                WaitFor(() => workspace.ActiveInspectorFile?.FullPath == path && sourceViewport.IsEffectivelyVisible &&
                    raw.GetValue(workspace) is string literalSource && literalSource == source &&
                    eye.IsEffectivelyVisible && eye.IsEffectivelyEnabled && eye.IsChecked != true,
                    "The actual large local source is owned, its exact text is loaded, and the separate preview is available.");
                Require(!workspace.IsInspectorTextEditing && !editor.IsEffectivelyVisible && !smallHost.IsEffectivelyVisible,
                    "The original file is still in native source view without entering edit.");
                Click(window, eye);
                WaitFor(() => rows.IsEffectivelyVisible && viewport.IsEffectivelyVisible &&
                    rows.ItemsPanelRoot is VirtualizingStackPanel && rows.ItemCount > 100 &&
                    Find(first) is { } a && ValidLayout(a) && Find(second) is { } b && ValidLayout(b),
                    "Both exact mixed-language list rows mount and lay out on the actual virtual read-only surface.");
                var frozen = new[] { (Row: Find(first)!, Name: "Plantur"), (Row: Find(second)!, Name: "Bali Curls") };
                Require(!smallHost.IsEffectivelyVisible && !editor.IsEffectivelyVisible && !workspace.IsInspectorTextEditing &&
                    rows.ContainerFromIndex(rows.ItemCount - 1) is null &&
                    frozen.All(item => item.Row.Inlines!.OfType<Run>().Any(run =>
                        run.Text == item.Name && run.FontWeight == FontWeight.SemiBold)),
                    "Only the virtual viewer is active, its tail is unmounted, and both bold Latin runs survive.");
                var clipboard = window.Clipboard!;
                Require(frozen[0].Row.Focus() && frozen[0].Row.IsFocused,
                    "The actual virtual list's selectable text owns native keyboard focus.");
                clipboard.SetTextAsync("prior clipboard").GetAwaiter().GetResult();
                var mods = Application.Current?.PlatformSettings?.HotkeyConfiguration.SelectAll
                    .FirstOrDefault(key => key.Key == Key.A)?.KeyModifiers;
                Require(mods is KeyModifiers.Control or KeyModifiers.Meta, "Native Select All has a primary modifier.");
                Press(Key.A, PhysicalKey.A, mods == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control);
                Press(Key.C, PhysicalKey.C, ClipboardModifier(Key.C));
                WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == source,
                    "Native Copy All returns original Markdown, literal CR/LF and the unmounted tail exactly.");
                Require(utf8.GetBytes(clipboard.TryGetTextAsync().GetAwaiter().GetResult()!).SequenceEqual(exact) &&
                    File.ReadAllBytes(path).SequenceEqual(exact) && writes == 0,
                    "The raw logical source round-trips byte for byte without a file write.");
                Console.WriteLine("Native virtual Markdown list preflight: both owned frozen rows mounted, unmounted tail copied byte-exact, no editor.");
                Require(frozen.All(item => item.Row.FlowDirection == FlowDirection.RightToLeft),
                    "Native virtual Markdown list red: both Latin-leading Arabic list prose blocks need RTL in the virtual read-only Files preview.");

                foreach (var (row, _) in frozen)
                {
                    var a = row.TextLayout.HitTestTextPosition(0).Center;
                    var b = row.TextLayout.HitTestTextPosition(1).Center;
                    var grid = row.GetVisualAncestors().OfType<Grid>().First(item => item.Classes.Contains("markdownListRow"));
                    var marker = grid.Children.OfType<TextBlock>().Single();
                    Require(a.X < b.X && Math.Abs(a.Y - b.Y) < 1 && marker.Text == "•" && Grid.GetColumn(marker) == 0 &&
                        marker.FlowDirection == FlowDirection.LeftToRight && grid.FlowDirection == FlowDirection.LeftToRight,
                        "Latin glyph order and the left-side list gutter survive independently of prose direction.");
                }

                SelectableTextBlock? pill = null;
                FindTextBlock? task = null, fence = null;
                CheckBox? box = null;
                WaitFor(() => Find(english) is not null &&
                    (task = rows.GetVisualDescendants().OfType<FindTextBlock>().FirstOrDefault(block =>
                        block.IsEffectivelyVisible && block.Classes.Contains("markdownProse") &&
                        Text(block).StartsWith(taskProse, StringComparison.Ordinal))) is not null &&
                    (pill = rows.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault(block =>
                        block.IsEffectivelyVisible && block.Classes.Contains("markdownInlineCodeText") &&
                        block.Text == "npm --version")) is not null &&
                    (fence = rows.GetVisualDescendants().OfType<FindTextBlock>().FirstOrDefault(block =>
                        block.IsEffectivelyVisible && block.Classes.Contains("markdownCodeText") &&
                        Text(block).TrimEnd('\r', '\n') == code)) is not null &&
                    (box = rows.GetVisualDescendants().OfType<CheckBox>().SingleOrDefault(block =>
                        block.IsEffectivelyVisible)) is not null,
                    "The actual virtual surface realizes the English item, Arabic task, and both code presentations.");
                Require(Find(english)!.FlowDirection == FlowDirection.LeftToRight &&
                    task!.FlowDirection == FlowDirection.RightToLeft && pill!.FlowDirection == FlowDirection.LeftToRight &&
                    fence!.FlowDirection == FlowDirection.LeftToRight &&
                    box is { IsChecked: false, IsEnabled: false, FlowDirection: FlowDirection.LeftToRight },
                    "Only list prose opts into RTL; inline/fenced code, English and the disabled task control stay unchanged.");
                Click(window, box!);
                Pump(150);
                Require(box!.IsChecked == false && !workspace.IsInspectorTextEditing && writes == 0 &&
                    File.ReadAllBytes(path).SequenceEqual(exact) &&
                    reader.GetThread(thread.ThreadId) is { Turns.Count: 0 } && reader.ReadComposerQueue().Count == 0,
                    "The read-only task cannot write or open an editor, and preview/copy sends no messages.");
                Console.WriteLine("Native virtual Markdown list accepted: local RTL prose, unchanged gutter/code/task, byte-exact full source copy.");

                FindTextBlock? Find(string text) => rows.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(block =>
                    block.IsEffectivelyVisible && block.Classes.Contains("markdownProse") && Text(block) == text);

                void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers)
                {
                    window.KeyPress(key, modifiers, physical, null);
                    window.KeyRelease(key, modifiers, physical, null);
                    Pump(70);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { root.Delete(recursive: true); }

        static string Text(FindTextBlock block) => block.Text ?? block.Inlines?.Text ?? "";
        static bool ValidLayout(FindTextBlock block) => block.Bounds.Width > 0 && block.TextLayout.TextLines.Count > 0 &&
            block.TextLayout.HitTestTextPosition(0).Height > 0;
    }
}
