using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void TerminalNodeFrame()
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Unix file URI fixture.");
        var temp = Directory.CreateTempSubdirectory("lc-esm-");
        try
        {
            var root = temp.CreateSubdirectory("checkout");
            var first = Path.Combine(root.FullName, "boom.mjs");
            var second = Path.Combine(root.CreateSubdirectory("my app").FullName, "next.mjs");
            File.WriteAllLines(first, Enumerable.Range(1, 12).Select(i => $"// first source line {i}"));
            File.WriteAllLines(second, Enumerable.Range(1, 12).Select(i => $"// second source line {i}"));
            var outside = Path.Combine(temp.FullName, "outside.mjs");
            File.WriteAllText(outside, "// outside scope");
            var linked = Path.Combine(root.FullName, "linked.mjs");
            File.CreateSymbolicLink(linked, outside);
            using var engine = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "workspace.sqlite"));
            engine.WriteSetting("project.location:terminal-fixture", root.FullName);
            var conversation = engine.CreateThread("terminal-fixture", "Terminal fixture", "Stack output", Selection);
            var workspace = new MainWindowViewModel(engine) { ActiveThread = conversation };
            using var tab = new TerminalTab("fixture-terminal", "Inert stack output", "");
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var route = (ProjectActionRoute)typeof(MainWindowViewModel).GetMethod("CurrentInteractiveTerminalRoute", hidden)!
                .Invoke(workspace, [])!;
            var owner = typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!;
            owner.SetValue(tab, route);
            workspace.Terminals.Add(tab);
            workspace.ActiveTerminal = tab;
            workspace.IsTerminalOpen = true;
            var drawer = new TerminalDrawer { DataContext = workspace };
            var window = new Window { Width = 1700, Height = 420, Content = drawer };
            window.Show();
            try
            {
                // Frozen terminal-links.test.ts:96. No shell, interpreter, URL launcher or provider.
                Pump(100);
                var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                const string prefix = "    at main (";
                static string Frame(string path, string location) =>
                    prefix + "file://" + path.Replace(" ", "%20", StringComparison.Ordinal) + location + ")";
                string[] frames = [Frame(first, ":2:9"), Frame(second, "#v1:10:15"),
                    Frame(outside, ":1:1"), Frame(linked, ":1:1")];
                tab.ScreenBuffer.FeedText(string.Join("\r\n", frames));
                Pump(110);
                var screen = tab.ScreenBuffer.GetSnapshot(0);
                Require(canvas.Session == tab && frames.Select((text, row) => screen.Columns > text.Length &&
                    new string(screen.Lines[row].Take(text.Length).Select(cell => cell.Char).ToArray()) == text).All(ok => ok),
                    "all four stack frames are visible on separate complete terminal rows");
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                ClickCell(0, prefix.Length, RawInputModifiers.None);
                ClickCell(0, prefix.Length - 1, mod);
                ClickCell(0, frames[0].Length - 1, mod);
                Pump(185);
                Require(workspace.ActiveInspectorFile is null && workspace.OpenFiles.Count == 0,
                    "plain clicks and parentheses are not source links");

                ClickCell(0, frames[0].Length - 2, mod);
                for (var i = 0; i < 110 && workspace.ActiveInspectorFile is null; i++) Pump(20);
                var exact = workspace.ActiveInspectorFile is { LineRange: "2", Column: 9 } file && file.FullPath == first;
                Require(exact && canvas.IsFocused && workspace.OpenFiles.Count == 1,
                    $"Node frame click: exact={exact}, focused={canvas.IsFocused}, tabs={workspace.OpenFiles.Count}");
                WaitFor(() => workspace.InspectorFileLines.Any(row => row.IsTarget && row.Number == 2 &&
                    row.Text == "// first source line 2"), "the inspector marks the first source at line two");

                foreach (var row in new[] { 2, 3 })
                {
                    ClickCell(row, prefix.Length, mod);
                    Pump(245);
                    Require(workspace.ActiveInspectorFile?.FullPath == first && workspace.OpenFiles.Count == 1,
                        "out-of-checkout files and in-checkout symlinks never enter the inspector");
                }
                owner.SetValue(tab, route with { ThreadId = "stale-owner" });
                ClickCell(1, frames[1].IndexOf("#v1", StringComparison.Ordinal), mod);
                Pump(245);
                Require(workspace.ActiveInspectorFile?.FullPath == first && workspace.OpenFiles.Count == 1,
                    "the same checkout is not sufficient when the visible thread no longer owns the tab");
                owner.SetValue(tab, route);
                ClickCell(1, frames[1].IndexOf("%20", StringComparison.Ordinal) + 1, mod);
                WaitFor(() => workspace.ActiveInspectorFile is { LineRange: "10", Column: 15 } target &&
                    target.FullPath == second && workspace.InspectorFileLines.Any(row => row.IsTarget && row.Number == 10 &&
                        row.Text == "// second source line 10"), "the versioned, encoded path resolves to the second source at 10:15");
                Require(canvas.IsFocused && workspace.OpenFiles.Count == 2 && engine.GetThread(conversation.ThreadId)!.Turns.Count == 0,
                    "only the two local sources opened, with no focus transfer or send");
                Console.WriteLine("Node stack: two distinct local sources at 2:9 and 10:15; encoded space, #v1; outside, link and stale owner rejected.");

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
