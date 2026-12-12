using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void TerminalCompilerLocation()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-terminal-compiler-location-");
        try
        {
            var root = temp.CreateSubdirectory("checkout").FullName;
            var source = Path.Combine(root, "main.go");
            File.WriteAllLines(source, Enumerable.Range(1, 12).Select(i => $"// source line {i}"));
            var outside = Path.Combine(temp.FullName, "outside.go");
            File.WriteAllText(outside, "// outside scope");
            using var engine = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "workspace.sqlite"));
            engine.WriteSetting("project.location:terminal-fixture", root);
            var conversation = engine.CreateThread("terminal-fixture", "Terminal fixture", "Compiler output", Selection);
            var workspace = new MainWindowViewModel(engine) { ActiveThread = conversation };
            using var tab = new TerminalTab("fixture-terminal", "Inert compiler output", "");
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            var route = typeof(MainWindowViewModel).GetMethod("CurrentInteractiveTerminalRoute", hidden)!.Invoke(workspace, []);
            typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(tab, route);
            workspace.Terminals.Add(tab);
            workspace.ActiveTerminal = tab;
            workspace.IsTerminalOpen = true;

            var drawer = new TerminalDrawer { DataContext = workspace };
            var window = new Window { Width = 745, Height = 350, Content = drawer };
            window.Show();
            try
            {
                const string diagnostic = "./main.go:10:5: undefined: x";
                tab.ScreenBuffer.FeedText(diagnostic + "\r\n./missing.go:3:1: missing\r\n../outside.go:1:1: outside");
                Pump(100);
                var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                Require(ReferenceEquals(canvas.Session, tab), "actual terminal canvas shows synthetic compiler output without a shell");
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                ClickCell(row: 0, col: 3, RawInputModifiers.None);
                ClickCell(row: 0, col: "./main.go:10:5".Length, mod);
                ClickCell(row: 0, col: diagnostic.IndexOf("undefined", StringComparison.Ordinal), mod);
                ClickCell(row: 1, col: 3, mod);
                ClickCell(row: 2, col: 4, mod);
                Pump(140);
                Require(workspace.ActiveInspectorFile is null && workspace.OpenFiles.Count == 0,
                    "plain selection, delimiter/prose, nonexistent and out-of-checkout references do not open the inspector");

                // Force an absolute, foreign path to wrap just before its
                // otherwise valid-looking local basename. It is not a new
                // logical line, despite the relative-looking continuation.
                var columns = tab.ScreenBuffer.GetSnapshot(0).Columns;
                tab.ScreenBuffer.FeedText("\r\n/" + new string('x', columns - 2) + "/main.go:10:5: undefined: x");
                Pump(70);
                var continuation = tab.ScreenBuffer.GetSnapshot(0).Lines[4];
                Require(new string(continuation.Take(12).Select(cell => cell.Char).ToArray()) == "main.go:10:5",
                    "VT autowrap placed the unowned diagnostic suffix at the next physical row");
                ClickCell(row: 4, col: 3, mod);
                Pump(150);
                Require(workspace.ActiveInspectorFile is null,
                    "a physical-row suffix of a wrapped out-of-scope path cannot open an unrelated local source file");

                ClickCell(row: 0, col: 3, mod);
                for (var i = 0; i < 100 && workspace.ActiveInspectorFile is null; i++) Pump(25);
                Require(workspace.ActiveInspectorFile is { LineRange: "10", Column: 5 } opened &&
                    opened.FullPath == source && workspace.OpenFiles.Count == 1,
                    "the frozen compiler location opens exactly main.go at 10:5 without including its trailing diagnostic colon");

                if (OperatingSystem.IsWindows())
                {
                    var sourceFolder = Directory.CreateDirectory(Path.Combine(root, "src folder")).FullName;
                    var windowsSource = Path.Combine(sourceFolder, "my file.cs");
                    File.WriteAllLines(windowsSource, Enumerable.Range(1, 12).Select(i => $"// Windows source line {i}"));
                    var foreignFolder = Directory.CreateDirectory(Path.Combine(temp.FullName, "checkout other")).FullName;
                    var foreign = Path.Combine(foreignFolder, "my file.cs");
                    File.WriteAllText(foreign, "// not in the terminal checkout");
                    window.Width = 1500;
                    Pump(145);
                    var absolute = $"1>{windowsSource}(10,5)";
                    const string relative = @".\src folder\my file.cs:7:3";
                    tab.ScreenBuffer.FeedText($"\u001b[2J\u001b[H{absolute}: error CS0000\r\n{relative}: warning CS0001\r\n{foreign}(1,1): error");
                    Pump(145);
                    var windowsScreen = tab.ScreenBuffer.GetSnapshot(0);
                    Require(new string(windowsScreen.Lines[0].Take(absolute.Length).Select(cell => cell.Char).ToArray()) == absolute,
                        "the full Windows path with spaces is rendered on one native terminal row");
                    ClickCell(0, 5, RawInputModifiers.None);
                    ClickCell(0, absolute.Length, mod);
                    ClickCell(2, 5, mod);
                    Pump(165);
                    Require(workspace.ActiveInspectorFile?.FullPath == source && workspace.OpenFiles.Count == 1,
                        "plain click, diagnostic suffix and the existing adjacent checkout never open a file");
                    ClickCell(0, 5, mod);
                    for (var i = 0; i < 100 && workspace.ActiveInspectorFile?.FullPath != windowsSource; i++) Pump(25);
                    Require(canvas.IsFocused && workspace.ActiveInspectorFile is { LineRange: "10", Column: 5 } selected &&
                        selected.FullPath == windowsSource && workspace.OpenFiles.Count == 2,
                        "real Windows Ctrl+click opens the scoped absolute MSBuild destination and focuses the terminal");
                    ClickCell(1, 6, mod);
                    for (var i = 0; i < 100 && workspace.ActiveInspectorFile?.LineRange != "7"; i++) Pump(25);
                    Require(workspace.ActiveInspectorFile is { LineRange: "7", Column: 3 } same && same.FullPath == windowsSource &&
                        workspace.OpenFiles.Count == 2, "Windows backslash-relative location reuses that tab at the exact line and column");
                }

                void ClickCell(int row, int col, RawInputModifiers mods)
                {
                    var cellWidth = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                    var cellHeight = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                    var local = new Point(14 + (col + 0.5) * cellWidth, 10 + (row + 0.5) * cellHeight);
                    var point = canvas.TranslatePoint(local, window) ?? throw new InvalidOperationException("Missing terminal canvas.");
                    window.MouseDown(point, MouseButton.Left, mods);
                    window.MouseUp(point, MouseButton.Left, mods);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            }
        }
        finally { temp.Delete(recursive: true); }
    }
}
