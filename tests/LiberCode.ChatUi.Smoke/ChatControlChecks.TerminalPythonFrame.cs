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
    internal static void TerminalPythonFrame()
    {
        var temp = Directory.CreateTempSubdirectory("lc-py-");
        try
        {
            var root = temp.CreateSubdirectory("local app").FullName;
            var source = Path.Combine(root, "x.py");
            File.WriteAllLines(source, Enumerable.Range(1, 12).Select(i => $"# source line {i}"));
            var outside = Path.Combine(temp.FullName, "outside.py");
            File.WriteAllText(outside, "# outside scope");
            var linked = Path.Combine(root, "linked.py");
            if (!OperatingSystem.IsWindows()) File.CreateSymbolicLink(linked, outside);
            using var engine = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "workspace.sqlite"));
            engine.WriteSetting("project.location:terminal-fixture", root);
            var conversation = engine.CreateThread("terminal-fixture", "Terminal fixture", "Compiler output", Selection);
            var workspace = new MainWindowViewModel(engine) { ActiveThread = conversation };
            using var tab = new TerminalTab("fixture-terminal", "Inert compiler output", "");
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var route = typeof(MainWindowViewModel).GetMethod("CurrentInteractiveTerminalRoute", hidden)!.Invoke(workspace, []);
            typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(tab, route);
            workspace.Terminals.Add(tab);
            workspace.ActiveTerminal = tab;
            workspace.IsTerminalOpen = true;

            var drawer = new TerminalDrawer { DataContext = workspace };
            var window = new Window { Width = 1700, Height = 420, Content = drawer };
            window.Show();
            try
            {
                // Frozen terminal-links.test.ts:139. Feed VT cells only; there is no shell or interpreter.
                Pump(100);
                var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                var frame = $"  File \"{source}\", line 12, in f";
                tab.ScreenBuffer.FeedText(frame + $"\r\n  File \"{outside}\", line 1, in f" +
                    $"\r\n  File \"{linked}\", line 2, in f\r\n  File \"x.py\", line 7, in g");
                Pump(110);
                var screen = tab.ScreenBuffer.GetSnapshot(0);
                Require(ReferenceEquals(canvas.Session, tab) && screen.Columns > frame.Length &&
                    new string(screen.Lines[0].Take(frame.Length).Select(cell => cell.Char).ToArray()) == frame,
                    "the active terminal shows the complete quoted Python frame, including its spaces");
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var start = frame.IndexOf(source, StringComparison.Ordinal);
                ClickCell(0, start + 2, RawInputModifiers.None);
                ClickCell(0, start - 1, mod);
                ClickCell(0, start + source.Length, mod);
                ClickCell(0, frame.IndexOf("12, in", StringComparison.Ordinal), mod);
                ClickCell(1, start + 2, mod);
                ClickCell(2, start + 2, mod);
                Pump(205);
                Require(workspace.ActiveInspectorFile is null && workspace.OpenFiles.Count == 0,
                    "ordinary selection, quote marks, line suffix, foreign and symlink frames never open a file");
                ClickCell(0, start + 4, mod);
                for (var i = 0; i < 110 && workspace.ActiveInspectorFile is null; i++) Pump(20);
                Require(workspace.ActiveInspectorFile is { LineRange: "12", Column: null } opened &&
                    opened.FullPath == source && workspace.OpenFiles.Count == 1,
                    "modifier-click inside the quoted Python path opens exactly its following line number");
                WaitFor(() => workspace.InspectorFileLines.Any(row => row.IsTarget && row.Number == 12 && row.Text == "# source line 12"),
                    "the actual source preview resolves and marks Python line twelve");
                ClickCell(3, start + 1, mod);
                WaitFor(() => workspace.ActiveInspectorFile?.LineRange == "7",
                    "a new relative frame resolves against the same owned terminal checkout");
                Require(canvas.IsFocused && workspace.ActiveInspectorFile?.FullPath == source && workspace.OpenFiles.Count == 1 &&
                    engine.GetThread(conversation.ThreadId)!.Turns.Count == 0,
                    "the same local tab is reused without a turn or a focus transfer");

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
