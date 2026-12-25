using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native presentation only: the existing Linux same-identity append
    // notification must not erase a reader's explicit no-wrap preference.
    internal static void NativeObservedSourceWrapRetention()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        if (!OperatingSystem.IsLinux() || !ProjectContentSearch.IsSupported)
            throw new PlatformNotSupportedException("Linux descriptor watcher is required.");
        const string project = "native-observed-source-wrap-retention", draft = "Keep original unsent draft.";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var path = Path.Combine(checkout.FullName, "alpha.txt");
        var peer = Path.Combine(checkout.FullName, "beta.txt");
        var longLine = "log: " + string.Concat(Enumerable.Repeat("alpha bravo charlie ", 48));
        var peerLine = longLine.Replace("log:", "peer:", StringComparison.Ordinal);
        var source = longLine + "\n" + string.Join('\n', Enumerable.Range(2, 59).Select(i => $"ordinary log line {i}")) + "\n";
        const string append = "accepted first append\n", second = "accepted second append\n";
        var peerSource = peerLine + "\nordinary peer\n";
        File.WriteAllText(path, source); File.WriteAllText(peer, peerSource);
        var peerTime = File.GetLastWriteTimeUtc(peer);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"),
            ("project.location:" + project, checkout.FullName)]);
        var thread = store.CreateThread(project, "Fixture", "Observed source wrap", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var selectable = typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden)!;
        var watcher = typeof(MainWindowViewModel).GetField("_observedSourceWatch", hidden)!;
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(150);
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            vm.SelectInspectorTabCommand.Execute("Files");
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            var outer = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
            var inner = panel.FindControl<ScrollViewer>("InspectorSourceHorizontal")!;
            var bar = panel.FindControl<ScrollBar>("InspectorSourceHorizontalBar")!;
            var toggle = panel.FindControl<Button>("InspectorSourceWrap")!;
            Open("alpha.txt", path);
            WaitFor(() => Row(1)?.Text == longLine && Row(2) is { Bounds.Height: > 0 } shortRow &&
                Row(1)!.Bounds.Height > shortRow.Bounds.Height * 2 && watcher.GetValue(vm) is not null &&
                toggle.IsEffectivelyVisible && toggle.IsEffectivelyEnabled && !bar.IsEffectivelyVisible,
                "actual mounted long source begins wrapped with the existing production watcher");
            var owner = vm.ActiveInspectorFile;
            var oldWatch = watcher.GetValue(vm);
            Require(owner?.FullPath == path && Original(source) && Equals(selectable.GetValue(vm), source),
                "actual original source and persisted draft are exact");
            Click(window, toggle);
            WaitFor(() => NoWrap(1) && bar.IsEffectivelyVisible && bar.Maximum > 100 &&
                inner.Extent.Width - inner.Viewport.Width > 100,
                "actual physical toggle switches the long source to one measured logical row");
            Drag(toRight: true);
            WaitFor(() => inner.Offset.X > 100 && Math.Abs(inner.Offset.X - bar.Value) < 2,
                "actual physical thumb pans the same current source horizontally");
            var beforeX = inner.Offset.X;
            Require(Original(source) && ReferenceEquals(owner, vm.ActiveInspectorFile), "physical navigation does not edit the source");
            File.AppendAllText(path, append);
            WaitFor(() => Row(61)?.Text == append.TrimEnd('\n') && Equals(selectable.GetValue(vm), source + append),
                "the same production watcher publishes the exact external append, no reopen or command");
            Pump(120);
            Require(ReferenceEquals(owner, vm.ActiveInspectorFile) && ReferenceEquals(oldWatch, watcher.GetValue(vm)) &&
                ReferenceEquals(lines, panel.FindControl<ItemsControl>("FileLines")) && Original(source + append),
                "actual same-file owner, watcher, mounted viewport and persisted state are retained");
            Console.WriteLine("native observed source wrap preflight: actual wrapped source, physical toggle and thumb, accepted same-file watcher append and new exact mounted row");
            if (Row(1)?.TextWrapping == TextWrapping.Wrap && !bar.IsEffectivelyVisible && inner.Offset.X < 1)
                throw new InvalidOperationException("native observed source wrap red: accepted append erases the explicit no-wrap mode and horizontal bar");
            WaitFor(() => NoWrap(1) && NoWrap(61) && BoundedX(),
                "accepted append keeps same owner's no-wrap presentation and bounded horizontal offset");
            Console.WriteLine($"native observed source wrap offset: before={beforeX:F1}, after={inner.Offset.X:F1}, maximum={bar.Maximum:F1}");

            // Start a real native thumb gesture on the first accepted view,
            // then allow a second external append while the pointer is held.
            // A stale gesture must not pan the replacement view.
            Drag(toRight: true);
            WaitFor(() => inner.Offset.X > 100 && Math.Abs(inner.Offset.X - bar.Value) < 2,
                "new physical thumb is independently usable after the first append");
            var held = ThumbPoint();
            window.MouseMove(held); window.MouseDown(held, MouseButton.Left);
            File.AppendAllText(path, second);
            WaitFor(() => Row(62)?.Text == second.TrimEnd('\n') &&
                Equals(selectable.GetValue(vm), source + append + second),
                "second actual production watcher append is displayed before held pointer release");
            WaitFor(() => NoWrap(1) && NoWrap(62) && BoundedX(), "second accepted snapshot retains the no-wrap mode");
            Require(ReferenceEquals(owner, vm.ActiveInspectorFile) && ReferenceEquals(oldWatch, watcher.GetValue(vm)) &&
                Original(source + append + second), "same owner and persisted state still exact after held append");
            var heldX = inner.Offset.X;
            var late = TrackEnd(toRight: heldX < bar.Maximum / 2);
            window.MouseMove(late, RawInputModifiers.LeftMouseButton); Pump(100);
            Require(Math.Abs(inner.Offset.X - heldX) < 2, "retired held thumb cannot pan the replacement source");
            window.MouseUp(late, MouseButton.Left); Pump(100);
            Require(Math.Abs(inner.Offset.X - heldX) < 2 && BoundedX(), "retired thumb release cannot pan the replacement source");
            var priorX = inner.Offset.X;
            var nextRight = priorX < bar.Maximum / 2;
            Drag(nextRight);
            WaitFor(() => Math.Abs(inner.Offset.X - priorX) > 100 && BoundedX(),
                "fresh explicit physical thumb still pans the replacement source");
            Require(Original(source + append + second), "source and draft remain exact after fresh gesture");

            Click(window, panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                ReferenceEquals(b.Command, vm.BackToInspectorFileTreeCommand)));
            WaitFor(() => vm.IsFileTreeVisible && !lines.IsEffectivelyVisible && !bar.IsEffectivelyVisible,
                "actual Files Back hides the old source and bar");
            Open("beta.txt", peer);
            WaitFor(() => Row(1)?.Text == peerLine && Row(1)!.TextWrapping == TextWrapping.Wrap &&
                !bar.IsEffectivelyVisible && inner.Offset.X < 1 && outer.Offset.Y < 1,
                "distinct local peer resets to ordinary wrapping and no prior offset");
            Require(Original(source + append + second), "no source mutation beyond fixture appends, no turn, no queue, no draft change");
            Console.WriteLine("native observed source wrap accepted: same-owner watcher append preserves no-wrap, bounded horizontal offset, stale held thumb retired, new thumb works and distinct peer resets");

            FindTextBlock? Row(int number) => lines.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(row =>
                row.IsEffectivelyVisible && row.DataContext is InspectorFileLine line && line.Number == number);
            bool NoWrap(int number) => Row(number) is { TextWrapping: TextWrapping.NoWrap, IsArrangeValid: true } row &&
                row.Bounds.Height > 0 && Row(2) is { Bounds.Height: > 0 } ordinary && row.Bounds.Height < ordinary.Bounds.Height * 1.5;
            bool BoundedX() => bar.IsEffectivelyVisible && bar.IsEffectivelyEnabled && bar.Maximum > 100 &&
                double.IsFinite(inner.Offset.X) && inner.Offset.X >= 0 && inner.Offset.X <= bar.Maximum + 1 &&
                Math.Abs(inner.Offset.X - bar.Value) < 2;
            Point ThumbPoint()
            {
                Thumb? thumb = null;
                Point point = default;
                WaitFor(() => bar.IsEffectivelyVisible && bar.IsEffectivelyEnabled &&
                    (thumb = bar.GetVisualDescendants().OfType<Thumb>().SingleOrDefault(t => t.IsEffectivelyVisible && t.Bounds.Width > 0)) is not null &&
                    window.InputHitTest(point = Center(thumb, window)) is Visual hit &&
                    (ReferenceEquals(hit, thumb) || thumb.IsVisualAncestorOf(hit)), "actual owned mounted scrollbar thumb is physically hit");
                return point;
            }
            Point TrackEnd(bool toRight)
            {
                var point = bar.TranslatePoint(new Point(toRight ? bar.Bounds.Width - 2 : 2, bar.Bounds.Height / 2), window)!.Value;
                return new(point.X + (toRight ? 20 : -20), point.Y);
            }
            void Drag(bool toRight)
            {
                var start = ThumbPoint(); var end = TrackEnd(toRight);
                window.MouseMove(start); window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton); window.MouseUp(end, MouseButton.Left); Pump(150);
            }
            void Open(string name, string expected)
            {
                Button? row = null;
                WaitFor(() => (row = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.IsEffectivelyVisible && b.Classes.Contains("file-tree-row") &&
                    b.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name)) is not null,
                    "actual local Files row mounts " + name);
                Click(window, row!);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == expected && vm.IsFileViewerVisible && lines.IsEffectivelyVisible,
                    "actual current local preview matches " + name);
            }
            bool Original(string expected) => File.ReadAllText(path) == expected && File.ReadAllText(peer) == peerSource &&
                File.GetLastWriteTimeUtc(peer) == peerTime && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                !vm.IsInspectorTextEditing && !vm.IsThreadFindOpen && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.ReadComposerQueue().Count == 0 && vm.ComposerText == draft;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
