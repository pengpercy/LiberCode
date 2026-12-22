using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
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
        CheckSourceSelection(edgeDragOnly: false);
        CheckSourceSelection(edgeDragOnly: true);
    }

    private static void CheckSourceSelection(bool edgeDragOnly)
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
            if (edgeDragOnly) panel.Margin = new Thickness(0, 33, 0, 41);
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
                if (edgeDragOnly)
                {
                    var origin = viewport.TranslatePoint(default, window) ?? throw new InvalidOperationException("Detached source viewport.");
                    var bottom = origin.Y + viewport.Bounds.Height;
                    var anchor = ClickableLineStart(5);
                    var near = new Point(anchor.X, bottom - 5);
                    var outside = new Point(anchor.X, bottom + 16);
                    var firstRow = rows.Single(row => row.DataContext is InspectorFileLine { Number: 5 });
                    var visibleLast = rows.Where(row => row.TranslatePoint(new Point(1, 8), window) is { } point &&
                        point.Y >= origin.Y && point.Y < bottom)
                        .Select(row => ((InspectorFileLine)row.DataContext!).Number).Max();
                    var initial = viewport.Offset.Y;
                    Require(outside.Y < window.Bounds.Height && viewport.Viewport.Height > 0 &&
                        viewport.Extent.Height - viewport.Viewport.Height - initial > 160 && visibleLast > 5,
                        "the genuine source viewport has visible rows and more content to scroll below it");
                    IPointer? held = null;
                    var outsideReachedCapturedRow = false;
                    lines.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
                    {
                        if (e.GetPosition(window).Y >= outside.Y - 0.5 && ReferenceEquals(e.Pointer.Captured, firstRow) &&
                            e.GetCurrentPoint(lines).Properties.IsLeftButtonPressed)
                        {
                            held = e.Pointer;
                            outsideReachedCapturedRow = true;
                        }
                    }, RoutingStrategies.Tunnel, handledEventsToo: true);
                    Reset();
                    window.MouseMove(anchor);
                    window.MouseDown(anchor, MouseButton.Left);
                    window.MouseMove(near, RawInputModifiers.LeftMouseButton);
                    window.MouseMove(outside, RawInputModifiers.LeftMouseButton);
                    try
                    {
                        Require(outsideReachedCapturedRow && firstRow.IsFocused && ReferenceEquals(held!.Captured, firstRow) &&
                            Read() == sentinel,
                            "a real left drag reaches outside the viewport while still captured by the original focused source row");
                        var timeout = System.Diagnostics.Stopwatch.StartNew();
                        while (viewport.Offset.Y < initial + 100 && timeout.Elapsed < TimeSpan.FromSeconds(3))
                        {
                            using var slice = new CancellationTokenSource(TimeSpan.FromMilliseconds(38));
                            Dispatcher.UIThread.MainLoop(slice.Token);
                            Pump(8);
                        }
                        Require(viewport.Offset.Y >= initial + 100,
                            "native source edge drag red: held mouse outside viewport scrolls the same checked-out source while retaining the anchor");
                        Require(Read() == sentinel && ReferenceEquals(held?.Captured, firstRow),
                            "autoscroll keeps the original pointer owner without copying anything");
                    }
                    finally { window.MouseUp(outside, MouseButton.Left); }
                    var releasedOffset = viewport.Offset.Y;
                    using (var stopProof = new CancellationTokenSource(TimeSpan.FromMilliseconds(145)))
                        Dispatcher.UIThread.MainLoop(stopProof.Token);
                    Pump(45);
                    Require(viewport.Offset.Y == releasedOffset && held?.Captured != firstRow,
                        "actual mouse release retires capture and leaves the offset unchanged across further timer ticks");
                    Press(Key.C, PhysicalKey.C);
                    Await(() => !vm.CopyingInspectorContents, "edge-drag range copy settles");
                    var copied = Read();
                    Require(copied is { Length: > 0 } &&
                        source.AsSpan(source.IndexOf("line 5\r\n", StringComparison.Ordinal)).StartsWith(copied.AsSpan(), StringComparison.Ordinal) &&
                        copied.Contains($"line {visibleLast + 1}\r\n", StringComparison.Ordinal),
                        "the copied exact CRLF range retains line 5 and includes a complete line initially outside the viewport");
                    Require(File.ReadAllText(path) == source && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                        store.ReadComposerQueue().Count == 0,
                        "edge scrolling and copying do not change source bytes or submit a conversation");
                    return;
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
