using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorCopyRegression() => InspectorFileClipboard();

    internal static void NativeInspectorSourceSelection()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "source-copy-fixture";
        const string sentinel = "unrelated workspace chrome";
        var temp = Directory.CreateTempSubdirectory("libercode-source-selection-");
        try
        {
            var checkout = temp.CreateSubdirectory("checkout");
            var path = Path.Combine(checkout.FullName, "notes.txt");
            var source = string.Concat(Enumerable.Range(1, 301).Select(i => $"line {i}\r\n"));
            File.WriteAllText(path, source);
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.sqlite"));
            store.WriteSetting($"project.location:{project}", checkout.FullName);
            var thread = store.CreateThread(project, "Fixture", "Select all", Selection);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == thread.ThreadId);
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 810, Height = 600, DataContext = vm, Content = panel };
            try
            {
                window.Show();
                window.Activate();
                Pump(150);
                vm.SelectInspectorTabCommand.Execute("Files");
                Button? FileRow() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode { Name: "notes.txt" });
                Await(() => FileRow() is { IsEffectivelyEnabled: true }, "the mounted Files tree lists the local text file");
                Click(window, FileRow()!);
                var lines = panel.FindControl<ItemsControl>("FileLines")!;
                var viewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
                Await(() => vm.ActiveInspectorFile?.FullPath == path && lines.IsEffectivelyVisible &&
                    vm.InspectorFileLines.FirstOrDefault()?.Text == "line 1" && viewport.Extent.Height > 3000,
                    "a real preview displays a bounded subset of the source");
                Pump(120);
                var rows = lines.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Where(item => item.DataContext is InspectorFileLine { Number: > 0 }).ToArray();
                Require(rows.Length is > 20 and < 301 && rows.All(row => row.Text != "line 301"),
                    "the file tail cannot be copied by selecting all currently mounted text");
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing clipboard");
                string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                void Reset() => clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                void Press(Key key, PhysicalKey physical)
                {
                    var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(key, modifier, physical, null);
                    window.KeyRelease(key, modifier, physical, null);
                    Pump(70);
                }
                void PointAt(Control target)
                {
                    var point = Center(target, window);
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                    Pump(80);
                }
                void CopyAll(string reason)
                {
                    Reset();
                    Press(Key.A, PhysicalKey.A);
                    Require(Read() == sentinel, "selecting text alone never writes the clipboard");
                    Press(Key.C, PhysicalKey.C);
                    Await(() => !vm.CopyingInspectorContents, "the scoped clipboard request settles");
                    Require(Read() == source, reason);
                }
                var gutter = lines.GetVisualDescendants().OfType<TextBlock>().Single(item =>
                    item is not SelectableTextBlock && item.Text == "1" && item.DataContext is InspectorFileLine { Number: 1 });
                PointAt(gutter);
                CopyAll("gutter Mod+A then Mod+C copies the whole source beyond displayed rows with the final newline");
                PointAt(rows[0]);
                CopyAll("a source line also takes whole-file keyboard ownership");
                viewport.Offset = new Vector(0, viewport.Extent.Height - viewport.Viewport.Height);
                Pump(120);
                Require(viewport.Offset.Y > 2000, "the preview has scrolled away from the selected start");
                Reset();
                Press(Key.C, PhysicalKey.C);
                Await(() => !vm.CopyingInspectorContents, "copy after scrolling settles");
                Require(Read() == source, "scrolling leaves whole-source selection intact");
                var last = rows[^1];
                PointAt(last);
                CopyAll("select all works from the last displayed source line");
                PointAt(last);
                last.SelectionStart = 0;
                last.SelectionEnd = 4;
                Reset();
                Press(Key.C, PhysicalKey.C);
                Require(Read() == "line", "a partial native text selection owns ordinary copy instead of the file");
                viewport.Offset = default;
                Pump(120);
                Point ClickableLineStart(int number)
                {
                    var line = lines.GetVisualDescendants().OfType<SelectableTextBlock>()
                        .Single(row => row.DataContext is InspectorFileLine f && f.Number == number);
                    var origin = line.TranslatePoint(new Point(1, 8), window)!.Value;
                    Require(window.InputHitTest(origin) == line,
                        "the real pointer is over the selected source line");
                    return origin;
                }
                var dragStart = ClickableLineStart(2);
                var dragEnd = ClickableLineStart(4);
                Reset();
                window.MouseMove(dragStart);
                window.MouseDown(dragStart, MouseButton.Left);
                window.MouseMove(dragEnd, RawInputModifiers.LeftMouseButton);
                window.MouseUp(dragEnd, MouseButton.Left);
                Pump(80);
                Require(Read() == sentinel, "a mounted source drag does not write without copy");
                Press(Key.C, PhysicalKey.C);
                Await(() => !vm.CopyingInspectorContents, "range copy settles");
                Require(Read() == "line 2\r\nline 3\r\n",
                    "native source viewport drag red: copying from line 2 to line 4 returns only the selected source span");
                Reset();
                File.AppendAllText(path, "not in the selected snapshot");
                Press(Key.C, PhysicalKey.C);
                Await(() => !vm.CopyingInspectorContents, "copy of a stale source range settles");
                Require(Read() == sentinel, "changed file bytes do not enter a stale source range copy");
                Press(Key.A, PhysicalKey.A);
                Press(Key.C, PhysicalKey.C);
                Await(() => !vm.CopyingInspectorContents, "the changed-file read settles");
                Require(Read() == sentinel && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "a later filesystem edit must not enter a previously selected snapshot");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { temp.Delete(recursive: true); }

        static void Await(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 200 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }
}
