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
    // Frozen terminal-links.test.ts:202–232. Exercise both physical halves on the real canvas.
    internal static void NativeTerminalWrappedWebLink()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string first = "see https://example.com/a";
        const string second = "/bc?x=1";
        const string url = "https://example.com/a/bc?x=1";
        var fixture = Directory.CreateTempSubdirectory("libercode-terminal-web-link-");
        try
        {
            var root = fixture.CreateSubdirectory("checkout");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:terminal-web-link-fixture", root.FullName);
            var thread = store.CreateThread("terminal-web-link-fixture", "Local", "Terminal URL", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var route = typeof(MainWindowViewModel).GetMethod("CurrentInteractiveTerminalRoute", hidden)!.Invoke(vm, [])
                ?? throw new InvalidOperationException("Missing local terminal route.");
            using var tab = new TerminalTab("web-link", "Inert terminal output", "");
            typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(tab, route);
            vm.Terminals.Add(tab);
            vm.ActiveTerminal = tab;
            vm.IsTerminalOpen = true;
            var drawer = new TerminalDrawer { DataContext = vm };
            var window = new Window { Width = 745, Height = 350, Content = drawer };
            var launched = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launched.Add);
            try
            {
                window.Show();
                Pump(135);
                var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                var original = tab.ScreenBuffer.GetSnapshot(0);
                Require(ReferenceEquals(canvas.Session, tab) && canvas.Focus() && original.Rows > 7 &&
                    original.Columns > first.Length + 10, "owned native canvas has enough physical fixture cells");
                var padding = original.Columns - first.Length;
                tab.ScreenBuffer.FeedText("\u001b[2J\u001b[2;1H" + new string(' ', padding) + first + second +
                    "\r\ndone\r\n" + new string(' ', padding) + first + "\r\n" + second + "\r\nafter");
                Pump(135);
                var snap = tab.ScreenBuffer.GetSnapshot(0);
                Require(snap.Columns == original.Columns &&
                    Row(1).Equals(new string(' ', padding) + first, StringComparison.Ordinal) &&
                    Row(2).StartsWith(second, StringComparison.Ordinal) &&
                    Row(3).StartsWith("done", StringComparison.Ordinal) &&
                    Row(4).Equals(Row(1), StringComparison.Ordinal) && Row(5).Equals(Row(2), StringComparison.Ordinal) &&
                    Row(6).StartsWith("after", StringComparison.Ordinal),
                    "identical painted physical rows have real VT autowrap versus authored CRLF provenance");

                ClickCell(2, 2, RawInputModifiers.None);
                ClickCell(5, 3, mod);
                ClickCell(1, padding + 2, mod);
                Require(launched.Count == 0, "ordinary click, authored hard-newline continuation and prefix prose do not launch");

                ClickCell(2, 4, mod);
                Require(launched.Select(uri => uri.AbsoluteUri).SequenceEqual([url]),
                    "W1034 red: a primary-modifier click on the physical continuation must open the complete soft-wrapped URL.");
                ClickCell(1, padding + 13, mod);
                Require(launched.Select(uri => uri.AbsoluteUri).SequenceEqual([url, url]),
                    "the first physical row launches the same complete logical URL, never a truncated prefix");
                ClickCell(2, second.Length + 2, mod);
                Require(launched.Count == 2 && vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0 &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.ReadComposerQueue().Count == 0 &&
                    tab.WorkingDirectory is null, "outside cells dispatch nothing and no shell, browser process, network or send is involved");
                Console.WriteLine("Native terminal wrapped link: both physical rows open one complete URL; authored hard newline does not join.");

                string Row(int row) => new(snap.Lines[row].Select(cell => cell.Char).ToArray());
                void ClickCell(int row, int col, RawInputModifiers modifiers)
                {
                    var point = canvas.TranslatePoint(new Point(14 + (col + .5) * width, 10 + (row + .5) * height), window)
                        ?? throw new InvalidOperationException("Missing owned terminal canvas coordinates.");
                    Require(ReferenceEquals(window.InputHitTest(point), canvas), "the actual native terminal owns the fixture pointer hit");
                    window.MouseMove(point, modifiers);
                    window.MouseDown(point, MouseButton.Left, modifiers);
                    window.MouseUp(point, MouseButton.Left, modifiers);
                    Pump(100);
                }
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
