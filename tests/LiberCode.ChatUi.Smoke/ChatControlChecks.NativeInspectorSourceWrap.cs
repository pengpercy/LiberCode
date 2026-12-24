using System.Reflection;
using Avalonia;
using Avalonia.Controls;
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
    // T3 FilePreviewPanel.tsx:1368-1370,1770-1778; ReadOnlySourcePreview.tsx:157.
    // The native local source-only presentation must retain its actual logical
    // reading anchor, not a pixel offset into the previous wrapping layout.
    internal static void NativeInspectorSourceWrap()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-source-wrap-fixture", draft = "Keep original unsent draft.";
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
        var thread = store.CreateThread(project, "Fixture", "Source wrapping", Selection);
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
            var field = panel.FindControl<TextBox>("InspectorSourceFind")!;
            var status = panel.FindControl<TextBlock>("InspectorSourceFindStatus")!;
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Open("alpha.ts", path);
            WaitFor(() => Row(5)?.Text == longLine && Row(50)?.Text == "const anchorWitness = 50;" &&
                Row(5)!.Bounds.Height > Row(50)!.Bounds.Height * 2 && outer.Extent.Height - outer.Viewport.Height > 2000,
                "actual bounded source layout wraps the exact long logical row over multiple measured lines");
            var ordinaryHeight = Row(50)!.Bounds.Height;
            var initialHeight = Row(5)!.Bounds.Height;
            Require(Row(5)!.TextWrapping == TextWrapping.Wrap && ordinaryHeight > 0 &&
                outer.Viewport.Width > 100 && Math.Abs(outer.Offset.X) < 1 && Unchanged(),
                "default existing source wrapping is physically measured and source/draft unchanged");
            Anchor(50);
            var before = RelativeY(Row(50)!);
            Require(Math.Abs(before - 8) < 4 && Unchanged(), "actual outer viewport placed logical row 50 at its reading anchor");
            Console.WriteLine("native source wrap preflight: exact local long source measured wrapped, outer viewport anchored at logical row 50, source/draft unchanged");
            if (Toggle() is null)
                throw new InvalidOperationException("native source wrap red: mounted read-only local source has no word-wrap toggle");
            Click(window, Toggle()!);
            WaitFor(() => Row(5)?.TextWrapping == TextWrapping.NoWrap &&
                Row(5)!.Bounds.Height < ordinaryHeight * 1.5 && Math.Abs(RelativeY(Row(50)!) - before) < 5,
                "physical no-wrap click produces one measured logical row and preserves the same outer reading anchor");
            var horizontal = lines.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault(s =>
                !ReferenceEquals(s, outer) && s.Viewport.Width > 0 && s.Extent.Width > s.Viewport.Width + 100);
            Require(horizontal is not null && outer.Offset.X < 1 && Row(5)!.Bounds.Height < initialHeight / 2,
                "only the source has actual horizontal overflow and no-wrap reduces its old measured height");
            horizontal!.Offset = new Vector(200, horizontal.Offset.Y);
            WaitFor(() => horizontal.Offset.X > 100 && Math.Abs(RelativeY(Row(50)!) - before) < 5,
                "actual source horizontal scroll leaves the outer vertical anchor unchanged");
            Click(window, Toggle()!);
            WaitFor(() => Row(5)?.TextWrapping == TextWrapping.Wrap && Row(5)!.Bounds.Height > ordinaryHeight * 2 &&
                Math.Abs(RelativeY(Row(50)!) - before) < 5 && lines.GetVisualAncestors().OfType<ScrollViewer>().All(s =>
                    s.Offset.X < 1 && s.Extent.Width <= s.Viewport.Width + 2),
                "physical rewrap restores measured lines, eliminates horizontal overflow and retains row 50");
            Require(Unchanged(), "presentation never mutates bytes, draft or session");

            Click(window, Toggle()!);
            WaitFor(() => Row(5)?.TextWrapping == TextWrapping.NoWrap, "no-wrap enabled for actual Find navigation");
            Require(Row(50)!.Focus(), "current mounted source owns focus");
            KeyStroke(Key.F, PhysicalKey.F, "f", primary);
            WaitFor(() => field.IsFocused && field.IsEffectivelyVisible, "actual local source Find opens");
            window.KeyTextInput("uniqueFindWitness");
            WaitFor(() => status.Text == "L120" && Row(120)?.FindQuery == "uniqueFindWitness" &&
                RelativeY(Row(120)!) >= 0 && RelativeY(Row(120)!) < outer.Viewport.Height,
                "existing Find still reveals a logical hit using the exact outer vertical viewport");
            KeyStroke(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
            WaitFor(() => !field.IsEffectivelyVisible, "Escape closes local source Find");
            Click(window, panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                ReferenceEquals(b.Command, vm.BackToInspectorFileTreeCommand)));
            WaitFor(() => vm.IsFileTreeVisible && !lines.IsEffectivelyVisible, "actual Files Back retires the current preview");
            Open("beta.ts", peer);
            WaitFor(() => Row(1)?.Text == peerLine && Row(1)!.TextWrapping == TextWrapping.Wrap &&
                Row(1)!.Bounds.Height > ordinaryHeight * 2 && outer.Offset.Y < 1 &&
                lines.GetVisualAncestors().OfType<ScrollViewer>().All(s => s.Offset.X < 1),
                "distinct peer source starts at default wrap and top with cleared horizontal state");
            Require(!vm.IsInspectorTextEditing && !vm.IsThreadFindOpen && Unchanged(),
                "read-only wrapping and Find leave exact original source bytes, draft, turns and queue untouched");
            Console.WriteLine("native source wrap accepted: physical wrap toggle, one measured logical row and real horizontal scroll, outer logical anchor retained on both toggles, Find reveals through outer viewport, peer resets without source/session mutation");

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
            void KeyStroke(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol); Pump(90);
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
