using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorSourceObservedAppend()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        if (!OperatingSystem.IsLinux() || !ProjectContentSearch.IsSupported) throw new PlatformNotSupportedException("Linux descriptor watcher is required.");
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("local").FullName;
        var path = Path.Combine(root, "stream.ts");
        const string first = "const first = 1;\n";
        const string last = "const second = 2;\n";
        File.WriteAllText(path, first);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:source-observed", root);
        var thread = store.CreateThread("source-observed", "Fixture", "Observed source", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var marks = typeof(FindTextBlock).GetProperty("ActiveFindOffset", hidden)!;
        var spans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
        var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            var field = panel.FindControl<TextBox>("InspectorSourceFind")!;
            var count = panel.FindControl<TextBlock>("InspectorSourceFindCount")!;
            FindTextBlock[] Rows() => lines.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(row => row.IsEffectivelyVisible && row.DataContext is InspectorFileLine { Number: > 0 }).ToArray();
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("stream.ts", path, null, "", ""));
            WaitFor(() => Rows().Any(row => row.Text == first.TrimEnd('\n')), "the initial real source row has mounted");
            var owner = vm.ActiveInspectorFile;
            Require(owner?.FullPath == path && vm.IsFileViewerVisible && !vm.IsInspectorTextEditing &&
                File.ReadAllText(path) == first, "the actual source is visible read-only in the mounted viewer");
            Console.WriteLine("W1086 preflight: actual source visible read-only in the mounted viewer.");
            File.AppendAllText(path, last); // Same inode, entirely outside the app's edit/refresh commands.
            WaitFor(() => Rows().Any(row => row.Text == last.TrimEnd('\n')),
                "W1086 red: the same mounted read-only source must display the externally appended text.");
            Require(ReferenceEquals(vm.ActiveInspectorFile, owner) &&
                ReferenceEquals(panel.FindControl<ItemsControl>("FileLines"), lines),
                "the active source and viewport stay mounted, with no reopen");
            var firstRow = Rows().Single(row => row.DataContext is InspectorFileLine { Number: 1 } &&
                row.Text == first.TrimEnd('\n'));
            Point? GlyphPoint()
            {
                if (!firstRow.IsEffectivelyEnabled || !firstRow.IsArrangeValid) return null;
                foreach (var rect in firstRow.TextLayout.HitTestTextRange(0, 1))
                {
                    if (rect.Width <= 0 || rect.Height <= 0) continue;
                    var glyph = new Point(firstRow.Padding.Left + rect.Center.X, firstRow.Padding.Top + rect.Center.Y);
                    if (firstRow.TranslatePoint(glyph, window) is { } point && window.InputHitTest(point) is Visual hit &&
                        (firstRow == hit || firstRow.IsVisualAncestorOf(hit))) return point;
                }
                return null;
            }
            WaitFor(() => GlyphPoint().HasValue, "the retained first source glyph owns its pointer target");
            var at = GlyphPoint() ?? throw new InvalidOperationException("The source glyph lost its pointer target.");
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            WaitFor(() => firstRow.IsFocused && Rows().Contains(firstRow), "the real glyph click focuses the same first row");
            window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");
            window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, "f");
            WaitFor(() => field.IsFocused, "physical Mod+F focuses the mounted source Find");
            window.KeyTextInput("second");
            WaitFor(() =>
            {
                var active = Rows().Where(row => marks.GetValue(row) is int).ToArray();
                return active.Length == 1 && active[0].DataContext is InspectorFileLine { Number: 2 } &&
                    active[0].Text == "const second = 2;" && marks.GetValue(active[0]) is 6 &&
                    ((ValueTuple<int, int>[])spans.Invoke(active[0], [])!).SequenceEqual([(6, 6)]) &&
                    count.Text == "1/1";
            }, "only the newly appended second token is highlighted in the mounted source");
            Require(!vm.IsInspectorTextEditing && !vm.IsThreadFindOpen && File.ReadAllText(path) == first + last &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0, "source observation neither edits nor sends");
            Console.WriteLine("Native source observed append: unchanged mounted viewer, exact second-only Find span.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
