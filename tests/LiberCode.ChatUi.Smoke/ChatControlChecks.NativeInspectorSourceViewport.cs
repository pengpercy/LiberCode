using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorSourceViewport()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-source-viewport-fixture";
        var temp = Directory.CreateTempSubdirectory("libercode-native-source-viewport-");
        try
        {
            var checkout = temp.CreateSubdirectory("checkout");
            var a = Path.Combine(checkout.FullName, "a.ts");
            var b = Path.Combine(checkout.FullName, "b.ts");
            File.WriteAllLines(a, Enumerable.Range(1, 190).Select(i => $"const fileA_{i} = {i};"));
            File.WriteAllLines(b, Enumerable.Range(1, 155).Select(i => $"const fileB_{i} = {i};"));
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.sqlite"));
            store.WriteSetting($"project.location:{project}", checkout.FullName);
            var owner = store.CreateThread(project, "Owned checkout", "Source viewport", Selection);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == owner.ThreadId);
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 780, Height = 610, Content = panel };
            try
            {
                window.Show();
                Pump(150);
                vm.SelectInspectorTabCommand.Execute("Files");
                var lines = panel.FindControl<ItemsControl>("FileLines")!;
                ScrollViewer Viewport() => lines.GetVisualAncestors().OfType<ScrollViewer>().First();
                Choose("a.ts", a, "const fileA_1 = 1;");
                var viewport = Viewport();
                Await(() => viewport.Viewport.Height > 100 && viewport.Extent.Height - viewport.Viewport.Height > 2000,
                    "the actual source preview lays out enough real A rows to support a deep offset");
                viewport.Offset = new Vector(viewport.Offset.X, 1800);
                Await(() => Math.Abs(viewport.Offset.Y - 1800) < 1, "the native source viewport accepted the initial deliberate A scroll");
                Pump(100);
                var originalOffset = viewport.Offset.Y;
                Back();
                Choose("b.ts", b, "const fileB_1 = 1;");
                var offsetB = viewport.Offset.Y;
                Back();
                Choose("a.ts", a, "const fileA_1 = 1;");
                var offsetA = viewport.Offset.Y;
                Require(Math.Abs(offsetB) < 1 && Math.Abs(offsetA - originalOffset) < 1,
                    $"a fresh file starts at its own top and returning to A restores its exact prior native viewport; A before={originalOffset}, B={offsetB}, A after={offsetA}");

                Back();
                panel.DataContext = null;
                panel = new RightPanelTabs { DataContext = vm };
                window.Content = panel;
                lines = panel.FindControl<ItemsControl>("FileLines")!;
                Pump(140);
                Choose("a.ts", a, "const fileA_1 = 1;");
                viewport = Viewport();
                Require(Math.Abs(viewport.Offset.Y - originalOffset) < 1,
                    "rebuilding the native Files view preserves A's reading position in the same workspace");

                var anchored = vm.OpenFileInRightPanelCommand.ExecuteAsync(new InlineFileReference("a.ts", a, "L150", "", "ts"));
                Await(() => anchored.IsCompleted, "the existing explicit source line address completes");
                anchored.GetAwaiter().GetResult();
                Await(() => vm.InspectorFileLines.Any(line => line is { Number: 150, IsTarget: true }) &&
                    lines.ContainerFromIndex(149) is Control row &&
                    row.TranslatePoint(new Point(0, row.Bounds.Height / 2), viewport) is { } point &&
                    point.Y >= 0 && point.Y < viewport.Viewport.Height && Math.Abs(viewport.Offset.Y - originalOffset) > 1,
                    "an explicit native source-line target takes priority over the stored deep offset");
                Require(vm.ActiveThread?.ThreadId == owner.ThreadId && store.GetThread(owner.ThreadId)!.Turns.Count == 0 &&
                    File.ReadLines(a).First() == "const fileA_1 = 1;" && File.ReadLines(b).First() == "const fileB_1 = 1;",
                    "read-only per-file scroll never changes the conversation or either source file");

                void Choose(string name, string file, string witness)
                {
                    Button? Row() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(x => x.IsEffectivelyVisible &&
                        x.Classes.Contains("file-tree-row") && x.CommandParameter is FileTreeNode node && node.Name == name);
                    Await(() => Row() is { IsEffectivelyEnabled: true }, "the actual owned Files tree shows " + name);
                    Click(window, Row()!);
                    Await(() => vm.ActiveInspectorFile?.FullPath == file && vm.IsFileViewerVisible && lines.IsEffectivelyVisible &&
                        vm.InspectorFileLines.FirstOrDefault()?.Text == witness &&
                        lines.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault()?.Extent.Height > 2000,
                        "the real selected file has loaded and measured its own distinct source contents");
                    Pump(110);
                }
                void Back()
                {
                    var back = panel.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible &&
                        ReferenceEquals(x.Command, vm.BackToInspectorFileTreeCommand));
                    Click(window, back);
                    Await(() => vm.IsFileTreeVisible && !lines.IsEffectivelyVisible, "the real Files Back button restores the tree");
                }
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
            for (var i = 0; i < 250 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }
}
