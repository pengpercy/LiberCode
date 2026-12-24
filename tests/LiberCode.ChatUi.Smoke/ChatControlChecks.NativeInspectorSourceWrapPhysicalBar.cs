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
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Additional physical scrollbar regression for accepted native source
    // wrap presentation; no separate frozen T3 or ledger credit.
    internal static void NativeInspectorSourceWrapPhysicalBar()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-source-wrap-physical-bar-fixture", draft = "Keep original unsent draft.";
        const string toggleName = "InspectorSourceWrap";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var path = Path.Combine(checkout.FullName, "alpha.ts");
        var peer = Path.Combine(checkout.FullName, "beta.ts");
        var longLine = "const longValue = '" + string.Concat(Enumerable.Repeat("alpha bravo charlie ", 48)) + "';";
        var peerLine = longLine.Replace("longValue", "peerValue", StringComparison.Ordinal);
        var source = string.Join('\n', Enumerable.Range(1, 190).Select(i => i switch
        {
            5 or 52 => longLine, 50 => "const anchorWitness = 50;", 120 => "const uniqueFindWitness = 120;",
            _ => $"const ordinary_{i} = {i};"
        })) + "\n";
        File.WriteAllText(path, source);
        File.WriteAllText(peer, peerLine + "\nordinary peer\n");
        var originals = new[] { path, peer }.ToDictionary(p => p, File.ReadAllBytes);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Physical source horizontal bar", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(150);
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            vm.SelectInspectorTabCommand.Execute("Files");
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            var outer = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
            Open("alpha.ts", path);
            WaitFor(() => Row(5)?.Text == longLine && Row(50)?.Text == "const anchorWitness = 50;" &&
                Row(5)!.Bounds.Height > Row(50)!.Bounds.Height * 2 && outer.Extent.Height - outer.Viewport.Height > 2000,
                "actual bounded source layout wraps the exact long logical row over multiple measured lines");
            var ordinaryHeight = Row(50)!.Bounds.Height;
            Anchor(50);
            var before = RelativeY(Row(50)!);
            Require(Math.Abs(before - 8) < 4 && Unchanged(), "outer logical row 50 anchors the exact owned source");
            Click(window, Toggle() ?? throw new InvalidOperationException("Missing mounted source wrap toggle."));
            var inner = panel.FindControl<ScrollViewer>("InspectorSourceHorizontal")!;
            var bar = panel.FindControl<ScrollBar>("InspectorSourceHorizontalBar")!;
            WaitFor(() => Row(52)?.TextWrapping == TextWrapping.NoWrap && Row(52)!.Bounds.Height < ordinaryHeight * 1.5 &&
                bar.IsAttachedToVisualTree() && bar.IsEffectivelyVisible && bar.Bounds.Width > 100 && bar.Maximum > 100 &&
                inner.Extent.Width - inner.Viewport.Width > 100 && Math.Abs(RelativeY(Row(50)!) - before) < 5,
                "fixed measured actual horizontal bar is present above the current long source");
            Require(!outer.IsVisualAncestorOf(bar) && Math.Abs(inner.Offset.X) < 1 && Math.Abs(bar.Value) < 1 &&
                Math.Abs(outer.Offset.X) < 1 && Unchanged(),
                "fixed bar is not at the bottom of the outer source and starts at left without mutation");
            var initialX = Row(52)!.TranslatePoint(default, outer)!.Value.X;
            var initialY = outer.Offset.Y;
            Console.WriteLine("native source wrap physical bar preflight: exact local mounted long source and fixed measured top horizontal bar, original x and row 50 anchor, source and draft unchanged");
            Drag(toRight: true);
            WaitFor(() => inner.Offset.X > 100 && Math.Abs(inner.Offset.X - bar.Value) < 2 &&
                Math.Abs(outer.Offset.Y - initialY) < 2 && Math.Abs(RelativeY(Row(50)!) - before) < 5 &&
                Row(52)!.TranslatePoint(default, outer) is { } shifted && shifted.X < initialX - 100,
                "actual fixed thumb drag physically shifts current long source horizontally without vertical anchor movement");
            Require(Unchanged(), "physical bar movement only changes displayed horizontal viewport");
            Drag(toRight: false);
            WaitFor(() => Math.Abs(inner.Offset.X) < 2 && Math.Abs(bar.Value) < 2 &&
                Math.Abs(outer.Offset.Y - initialY) < 2 && Math.Abs(RelativeY(Row(50)!) - before) < 5 &&
                Row(52)!.TranslatePoint(default, outer) is { } reset && Math.Abs(reset.X - initialX) < 2,
                "physical return drag restores original x and leaves vertical position unchanged");
            Drag(toRight: true);
            WaitFor(() => inner.Offset.X > 100 && Math.Abs(inner.Offset.X - bar.Value) < 2,
                "fresh actual drag moves before switching source");
            Click(window, panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                ReferenceEquals(b.Command, vm.BackToInspectorFileTreeCommand)));
            WaitFor(() => vm.IsFileTreeVisible && !lines.IsEffectivelyVisible && !bar.IsEffectivelyVisible,
                "actual Back hides fixed source-only bar");
            Open("beta.ts", peer);
            WaitFor(() => Row(1)?.Text == peerLine && Row(1)!.TextWrapping == TextWrapping.Wrap &&
                !bar.IsEffectivelyVisible && inner.Offset.X < 1 && outer.Offset.Y < 1,
                "actual distinct peer has default wrap, no old horizontal bar or offset");
            Require(!vm.IsInspectorTextEditing && !vm.IsThreadFindOpen && Unchanged(),
                "physical scrollbar gestures preserve source bytes, original unsent draft, no turns or queue");
            Console.WriteLine("native source wrap physical bar accepted: actual fixed thumb moves same source both directions without outer Y drift, returns to left, Back hides bar and peer resets, no source/session mutation");

            void Drag(bool toRight)
            {
                Thumb? thumb = null;
                Point start = default;
                WaitFor(() => bar.IsEffectivelyVisible && bar.IsEffectivelyEnabled &&
                    (thumb = bar.GetVisualDescendants().OfType<Thumb>().SingleOrDefault(t => t.IsEffectivelyVisible && t.Bounds.Width > 0)) is not null &&
                    window.InputHitTest(start = Center(thumb, window)) is Visual hit &&
                    (ReferenceEquals(hit, thumb) || thumb.IsVisualAncestorOf(hit)), "actual fixed scrollbar thumb has a physical hit inside mounted window");
                var end = bar.TranslatePoint(new Point(toRight ? bar.Bounds.Width - 2 : 2, bar.Bounds.Height / 2), window)!.Value;
                // The captured native thumb continues past its track in the
                // same way as the existing terminal scrollbar drag proof.
                end = new Point(end.X + (toRight ? 20 : -20), end.Y);
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                window.MouseUp(end, MouseButton.Left);
                Pump(150);
            }

            FindTextBlock? Row(int number) => lines.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(row =>
                row.IsEffectivelyVisible && row.DataContext is InspectorFileLine line && line.Number == number);
            Button? Toggle() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.Name == toggleName &&
                b.IsEffectivelyVisible && b.IsAttachedToVisualTree() && b.Bounds.Width > 0 && b.Bounds.Height > 0);
            double RelativeY(Control row) => row.TranslatePoint(default, outer)?.Y ?? double.NaN;
            void Anchor(int number)
            {
                var row = Row(number)!;
                outer.Offset = new Vector(0, outer.Offset.Y + RelativeY(row) - 8);
                WaitFor(() => Math.Abs(RelativeY(row) - 8) < 4, "exact outer native scroll reaches row 50");
                Pump(100);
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
            bool Unchanged() => originals.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.ReadComposerQueue().Count == 0;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
