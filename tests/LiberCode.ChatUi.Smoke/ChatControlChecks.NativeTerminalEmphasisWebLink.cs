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
    internal static void NativeTerminalEmphasisWebLink()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string url = "https://example.com/docs";
        const string frozen = "**" + url + "**";
        const string plain = "plain " + url;
        const int start = 2;
        var end = start + url.Length;
        var fixture = Directory.CreateTempSubdirectory("libercode-terminal-emphasis-link-");
        try
        {
            var checkout = fixture.CreateSubdirectory("checkout");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:terminal-emphasis-fixture", checkout.FullName);
            var thread = store.CreateThread("terminal-emphasis-fixture", "Local", "Terminal emphasis", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var route = typeof(MainWindowViewModel).GetMethod("CurrentInteractiveTerminalRoute", hidden)!.Invoke(vm, [])
                ?? throw new InvalidOperationException("Missing local terminal route.");
            using var tab = new TerminalTab("emphasis-web-link", "Inert terminal output", "");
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
                tab.ScreenBuffer.FeedText(frozen + "\r\n" + plain);
                Pump(150);
                var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                var screen = tab.ScreenBuffer.GetSnapshot(0);
                Require(ReferenceEquals(canvas.Session, tab) && canvas.Focus() && screen.Columns > frozen.Length + 3 &&
                    new string(screen.Lines[0].Take(frozen.Length).Select(cell => cell.Char).ToArray()) == frozen &&
                    new string(screen.Lines[1].Take(plain.Length).Select(cell => cell.Char).ToArray()) == plain,
                    "the exact frozen decorated row and ordinary link are mounted in one owned terminal");

                ClickAt(14, 1, mod);
                Require(launched.Select(item => item.AbsoluteUri).SequenceEqual([url]),
                    "an ordinary URL reaches the inert sink before checking the frozen wrapped text");
                launched.Clear();
                ClickAt(10, 0, RawInputModifiers.None);
                foreach (var col in new[] { 0, end + 1, 1, end, end + 2 }) ClickAt(col, 0, mod);
                Require(launched.Count == 0 && vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0,
                    "both opening stars, both closing stars, following padding and unmodified URL click are inert");
                Console.WriteLine("Native terminal emphasis preflight: exact row, ordinary link sink, and four inert stars.");

                ClickAt(start, 0, mod);
                Require(launched.Select(item => item.AbsoluteUri).SequenceEqual([url]),
                    "W1055 red: the first interior cell must dispatch the exact emphasized URL.");
                ClickAt(end - 1, 0, mod);
                Require(launched.Select(item => item.AbsoluteUri).SequenceEqual([url, url]) &&
                    vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0 &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0 && tab.WorkingDirectory is null,
                    "both inclusive URL endpoints dispatch only the exact URL via the owned, inert sink");
                Console.WriteLine("Native terminal emphasis: exact frozen URL at first and final interior cells; wrapper and padding are inert.");

                void ClickAt(int col, int row, RawInputModifiers modifiers)
                {
                    var point = canvas.TranslatePoint(new Point(14 + (col + .5) * width, 10 + (row + .5) * height), window)
                        ?? throw new InvalidOperationException("Missing owned terminal canvas coordinates.");
                    Require(ReferenceEquals(window.InputHitTest(point), canvas), "the mounted terminal canvas owns the physical cell hit");
                    window.MouseMove(point, modifiers);
                    window.MouseDown(point, MouseButton.Left, modifiers);
                    window.MouseUp(point, MouseButton.Left, modifiers);
                    // Isolate neighboring boundary probes from the platform double-click counter.
                    Pump(550);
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
