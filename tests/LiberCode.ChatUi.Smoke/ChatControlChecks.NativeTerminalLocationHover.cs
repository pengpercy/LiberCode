using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTerminalLocationHover()
    {
        // Frozen ThreadTerminalDrawer.browser.test.tsx:460: pending vs confirmed local file.
        var fixture = Directory.CreateTempSubdirectory("libercode-terminal-hover-");
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        try
        {
            var root = fixture.CreateSubdirectory("checkout");
            var path = Path.Combine(root.CreateSubdirectory("src").FullName, "main.ts");
            File.Create(path).Dispose();
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "test.sqlite"));
            store.WriteSetting("project.location:hover-fixture", root.FullName);
            var conversation = store.CreateThread("hover-fixture", "Local", "Terminal source", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = conversation };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var route = typeof(MainWindowViewModel).GetMethod("CurrentInteractiveTerminalRoute", hidden)!.Invoke(vm, []);
            using var tab = new TerminalTab("hover", "Inert output", "");
            using var other = new TerminalTab("other", "Other inert output", "");
            foreach (var item in new[] { tab, other })
            {
                typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(item, route);
                vm.Terminals.Add(item);
            }
            vm.ActiveTerminal = tab;
            vm.IsTerminalOpen = true;
            var drawer = new TerminalDrawer { DataContext = vm };
            var window = new Window { Width = 745, Height = 350, Content = drawer };
            window.Show();
            try
            {
                const string output = "src/main.ts:12:7\r\nmissing/file.ts:1:2\r\n../other.ts:9:1";
                tab.ScreenBuffer.FeedText(output);
                Pump(130);
                var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var key = OperatingSystem.IsMacOS() ? Key.LWin : Key.LeftCtrl;
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                Point Cell(int row, int col) => canvas.TranslatePoint(new Point(14 + (col + .5) * width, 10 + (row + .5) * height),
                    window) ?? throw new InvalidOperationException("Missing terminal canvas.");
                bool Is(StandardCursorType type) => canvas.Cursor?.ToString() == type.ToString();
                void Hover(int row, int col) => window.MouseMove(Cell(row, col), mod);
                bool Hand() => Is(StandardCursorType.Hand);
                bool Text() => Is(StandardCursorType.Ibeam);
                bool Closed() => vm.OpenFiles.Count == 0 && vm.ActiveInspectorFile is null;
                void Release() => window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);

                Require(canvas.Session == tab && canvas.Focus() && File.Exists(path) &&
                    TerminalCompilerLink.AtCell(tab.ScreenBuffer.GetSnapshot(0), (0, 6)) is { Path: "src/main.ts", Line: 12, Column: 7 },
                    "the real inert terminal has focus, the matched diagnostic and its existing local file");
                window.MouseMove(Cell(0, 2));
                Pump(210);
                Require(canvas.IsPointerOver && Text() && Closed(), "plain hover is never an activation");
                window.KeyPress(key, mod, PhysicalKey.None, null);
                Hover(0, 6);
                Pump(30);
                Require(canvas.IsPointerOver && Text() && Closed(), "pending metadata has no hand or navigation");
                for (var i = 0; i < 100 && !Hand(); i++) Pump(20);
                Require(Hand() && Closed(), $"Confirmed local hover: hand={Hand()}, text={Text()}, closed={Closed()}");
                Hover(0, 12);
                Require(Hand(), "moving within the same span keeps the confirmed state");
                Release();
                Pump(55);
                Require(Text(), "releasing the modifier clears the cursor without pointer movement");

                window.KeyPress(key, mod, PhysicalKey.None, null);
                Hover(0, 3);
                Hover(1, 5);
                Pump(420);
                Require(Text() && Closed(), "a missing path cannot inherit an earlier pending hit");
                Hover(2, 4);
                Pump(240);
                Require(Text(), "a traversal never gets an activation affordance");
                Hover(0, 4);
                Release();
                Pump(320);
                Require(Text(), "a released pending check cannot reactivate the hand");

                window.KeyPress(key, mod, PhysicalKey.None, null);
                Hover(0, 7);
                WaitFor(Hand, "an explicit renewed hover is independently confirmed");
                window.MouseWheel(Cell(0, 7), new Vector(0, 1), mod);
                Pump(50);
                Require(Text(), "a wheel gesture retires the highlighted span even at a boundary");
                Hover(0, 4);
                WaitFor(Hand, "the current span can be confirmed after a wheel gesture");
                tab.ScreenBuffer.FeedText("\u001b[2J\u001b[H" + output);
                Pump(80);
                Require(Text(), "redrawing the same text invalidates its old hover identity");
                Hover(0, 8);
                vm.SelectTerminalCommand.Execute(other);
                Pump(290);
                Require(canvas.Session == other && Text() && Closed(), "a pending hover cannot transfer to another terminal");
                vm.SelectTerminalCommand.Execute(tab);
                Pump(80);
                Hover(0, 6);
                WaitFor(Hand, "a fresh hit validates against the current terminal after reattachment");

                var navigation = typeof(MainWindowViewModel).GetField("_terminalCompilerNavigation", hidden)!;
                var before = (int)navigation.GetValue(vm)!;
                File.Move(path, path + ".moved");
                window.MouseDown(Cell(0, 6), MouseButton.Left, mod);
                window.MouseUp(Cell(0, 6), MouseButton.Left, mod);
                Pump(220);
                Release();
                Require((int)navigation.GetValue(vm)! == before + 1 && Closed() && Text() &&
                        store.GetThread(conversation.ThreadId)!.Turns.Count == 0,
                    "the real click independently rechecks the vanished file and cannot navigate using a cached hover");
                Console.WriteLine("Terminal hover: pending text, confirmed hand, missing text; release/wheel/redraw/tab clear; vanished click rejected.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
