using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorSourceFind()
    {
        // Frozen ReadOnlySourcePreview.browser.test.tsx:30-86. Use the desktop's real Find route and clipboard.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string source = "export const needle = \"findme\";\n";
        const string needle = "findme";
        const string chrome = "Surrounding workspace chrome";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("local").FullName;
        var path = Path.Combine(root, "other.ts");
        File.WriteAllText(path, source);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:source-find", root);
        var thread = store.CreateThread("source-find", "Fixture", chrome, Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var writes = 0;
        Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = (_, _, _) =>
        {
            Interlocked.Increment(ref writes);
            return Task.FromResult(WorkspaceTextSaveOutcome.Unavailable);
        };
        typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(vm, writer);
        var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            var viewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
            Button? FileRow() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                button.CommandParameter is FileTreeNode { IsDirectory: false } file && file.FullPath == path);
            WaitFor(() => FileRow() is { } entry && Hit(entry), "the local other.ts row owns the Files pointer target");
            Click(window, FileRow()!);
            SelectableTextBlock? First() => lines.GetVisualDescendants().OfType<SelectableTextBlock>().SingleOrDefault(row =>
                row.IsEffectivelyVisible && row.DataContext is InspectorFileLine { Number: 1 });
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && vm.IsFileViewerVisible && !vm.IsInspectorTextEditing,
                "the real Files click opens other.ts in the read-only viewer");
            var first = MountedFirstLine();
            var point = FirstGlyphPoint(first);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            WaitFor(() => first.IsFocused, "clicking the mounted source row gives it keyboard ownership");

            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Press(Key.F, PhysicalKey.F, "f", primary);
            var focused = panel.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(t => t.IsFocused && t.IsEffectivelyVisible);
            var local = focused is { IsReadOnly: false } && focused != panel.FindControl<TextBox>("FileTreeSearchField") &&
                focused != panel.FindControl<TextBox>("InspectorEditorFind") && focused != panel.FindControl<TextBox>("InspectorMarkdownFind") &&
                !vm.IsThreadFindOpen && !vm.IsInspectorTextEditing && first.IsEffectivelyVisible;
            Require(local, "Mod+F after a read-only source click must focus a local Find input");
            var query = focused!;
            window.KeyTextInput(needle);
            WaitFor(() => query.IsFocused && query.Text == needle && Marked(), "the exact visible findme span is active without Enter");

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing desktop clipboard");
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Reset() => clipboard.SetTextAsync(chrome).GetAwaiter().GetResult();
            Reset();
            var fileCopies = 0;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(vm.CopyingInspectorContents) && vm.CopyingInspectorContents) fileCopies++;
            };
            Press(Key.A, PhysicalKey.A, "a", primary);
            Require(query.IsFocused && Math.Min(query.SelectionStart, query.SelectionEnd) == 0 &&
                Math.Max(query.SelectionStart, query.SelectionEnd) == needle.Length &&
                !first.Classes.Contains("selectedSourceRow") && Read() == chrome && fileCopies == 0,
                "Find owns its native 0..6 selection; selecting cannot copy or select the source");
            var matchCase = panel.FindControl<ToggleButton>("InspectorSourceFindCase");
            Require(matchCase is not null && Hit(matchCase) && matchCase.Focus() && matchCase.IsFocused,
                "the non-editable match-case control of this source Find takes focus");
            Press(Key.A, PhysicalKey.A, "a", primary);
            Require(first.Classes.Contains("selectedSourceRow") && Read() == chrome && fileCopies == 0,
                "Mod+A on the Find button selects the file only, without writing the clipboard");
            Press(Key.C, PhysicalKey.C, "c", primary);
            WaitFor(() => fileCopies == 1 && !vm.CopyingInspectorContents && Read() == source,
                "one guarded clipboard operation copies only the source, including its final newline");

            Reset();
            Require(query.Focus() && query.IsFocused, "the same Find field can reclaim focus after whole-source selection");
            // Do not let a second Select All mask a stale whole-file copy handler.
            var expected = query.SelectionStart == query.SelectionEnd ? chrome : query.SelectedText;
            Press(Key.C, PhysicalKey.C, "c", primary);
            Require(fileCopies == 1 && !vm.CopyingInspectorContents && Read() == expected,
                "direct Copy on the refocused input cannot recopy the file");
            Reset();
            var inputCopies = 0;
            query.CopyingToClipboard += (_, _) => inputCopies++;
            Press(Key.A, PhysicalKey.A, "a", primary);
            Press(Key.C, PhysicalKey.C, "c", primary);
            WaitFor(() => inputCopies == 1 && Read() == needle && fileCopies == 1 && !vm.CopyingInspectorContents,
                "the native Find input owns Copy even after whole-file selection");
            Press(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
            WaitFor(() => !query.IsEffectivelyVisible && !matchCase!.IsEffectivelyVisible &&
                first is FindTextBlock block && string.IsNullOrEmpty(block.FindQuery) &&
                typeof(FindTextBlock).GetProperty("ActiveFindOffset", hidden)!.GetValue(block) is null,
                "Escape dismisses the local panel and removes the source highlight");
            Require(first.IsEffectivelyVisible && first.Text == source[..^1] && vm.ActiveInspectorFile?.FullPath == path &&
                !vm.IsInspectorTextEditing && !vm.IsThreadFindOpen && string.IsNullOrEmpty(vm.FileTreeSearchQuery) &&
                writes == 0 && File.ReadAllText(path) == source && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "read-only Find never changes the file, enters editing, filters the tree or sends a turn");

            SelectableTextBlock MountedFirstLine()
            {
                WaitFor(() => lines.IsEffectivelyVisible && viewport.IsEffectivelyVisible &&
                    vm.InspectorFileLines.FirstOrDefault()?.Text == source[..^1] &&
                    First() is { } row && row.Text == source[..^1] && row.IsArrangeValid,
                    "other.ts renders the exact first literal source line");
                return First()!;
            }

            Point FirstGlyphPoint(SelectableTextBlock row)
            {
                // The stretched column can extend past the ink; its center can hit the gutter's Grid.
                Point? Locate()
                {
                    if (!row.IsEffectivelyEnabled || !row.IsArrangeValid || !ReferenceEquals(First(), row) ||
                        row.Bounds.Width <= 0 || row.Bounds.Height <= 0 || row.Text != source[..^1]) return null;
                    foreach (var rect in row.TextLayout.HitTestTextRange(0, 1))
                    {
                        if (rect.Width <= 0 || rect.Height <= 0) continue;
                        var glyph = new Point(row.Padding.Left + rect.Center.X, row.Padding.Top + rect.Center.Y);
                        if (row.TranslatePoint(glyph, window) is { } at && window.InputHitTest(at) is Visual hit &&
                            (row == hit || row.IsVisualAncestorOf(hit))) return at;
                    }
                    return null;
                }
                WaitFor(() => Locate().HasValue, "the first rendered glyph of other.ts owns its actual pointer target");
                Console.WriteLine($"Source row pointer: centerHit={Hit(row)}, firstGlyphHit={Locate().HasValue}");
                return Locate() ?? throw new InvalidOperationException("The source glyph lost its pointer target.");
            }

            bool Marked()
            {
                if (first is not FindTextBlock block || block.Text != source[..^1] || block.FindQuery != needle ||
                    !block.IsEffectivelyVisible || block.SelectionStart != block.SelectionEnd) return false;
                var spans = ((int Offset, int Length)[])typeof(FindTextBlock).GetMethod("FindSpans", hidden)!.Invoke(block, [])!;
                var offset = source.IndexOf(needle, StringComparison.Ordinal);
                if (spans.Length != 1 || spans[0] != (offset, needle.Length) ||
                    typeof(FindTextBlock).GetProperty("ActiveFindOffset", hidden)!.GetValue(block) is not int active ||
                    active != offset) return false;
                var visible = false;
                foreach (var rect in block.TextLayout.HitTestTextRange(offset, needle.Length))
                {
                    if (rect.Width <= 0 || rect.Height <= 0 || block.TranslatePoint(rect.Position, viewport) is not { } p ||
                        p.X < 0 || p.Y < 0 || p.X + rect.Width > viewport.Bounds.Width + 1 ||
                        p.Y + rect.Height > viewport.Bounds.Height + 1) return false;
                    visible = true;
                }
                return visible;
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        bool Hit(Control target) => target.IsEffectivelyVisible && target.IsEffectivelyEnabled &&
            target.Bounds.Width > 0 && target.Bounds.Height > 0 && window.InputHitTest(Center(target, window)) is Visual hit &&
            (target == hit || target.IsVisualAncestorOf(hit));

        void Press(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physical, symbol);
            window.KeyRelease(key, modifiers, physical, symbol);
            Pump(75);
        }
    }
}
