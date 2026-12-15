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
    // Frozen terminal-links.test.ts:58–74 (627fa53f81e6cb92), real terminal
    // cell hit testing on static output with an inert per-window browser sink.
    internal static void NativeTerminalPrintedWebLink()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string url = "https://example.com/docs";
        const string output = "(https://example.com/docs), ./src/main.ts:12.";
        const int urlColumn = 10;
        const int sourceColumn = 35;
        var fixture = Directory.CreateTempSubdirectory("libercode-terminal-web-link-");
        try
        {
            var root = fixture.CreateSubdirectory("checkout");
            var path = Path.Combine(root.CreateSubdirectory("src").FullName, "main.ts");
            File.WriteAllLines(path, Enumerable.Range(1, 16).Select(i => $"// terminal line {i}"));
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:terminal-web-link-fixture", root.FullName);
            var thread = store.CreateThread("terminal-web-link-fixture", "Local", "Terminal URL", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var route = typeof(MainWindowViewModel).GetMethod("CurrentInteractiveTerminalRoute", hidden)!.Invoke(vm, [])
                ?? throw new InvalidOperationException("Missing local terminal route.");
            using var tab = new TerminalTab("web-link", "Inert terminal output", "");
            using var other = new TerminalTab("other-web-link", "Other inert terminal output", "");
            foreach (var item in new[] { tab, other })
            {
                typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(item, route);
                vm.Terminals.Add(item);
            }
            vm.ActiveTerminal = tab;
            vm.IsTerminalOpen = true;
            var drawer = new TerminalDrawer { DataContext = vm };
            var window = new Window { Width = 745, Height = 350, Content = drawer };
            var launched = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launched.Add);
            try
            {
                window.Show();
                tab.ScreenBuffer.FeedText(output);
                other.ScreenBuffer.FeedText(output);
                Pump(135);
                var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                Require(ReferenceEquals(canvas.Session, tab) && canvas.Focus() &&
                    FirstRow(tab, output.Length) == output && FirstRow(other, output.Length) == output,
                    "the owned native terminal draws the exact frozen printed row and the second terminal owns an independent copy");

                ClickAt(urlColumn, RawInputModifiers.None);
                ClickAt(0, mod);
                ClickAt(url.Length + 1, mod);
                ClickAt(url.Length + 2, mod);
                ClickAt(output.Length - 1, mod);
                Require(launched.Count == 0 && vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0,
                    "ordinary click, wrapping punctuation, separators and terminal period activate neither URL nor source");
                ClickAt(urlColumn, mod);
                Require(launched.Select(item => item.AbsoluteUri).SequenceEqual([url]),
                    "W1019 red: an explicit primary-modifier click must launch only the exact printed URL, without punctuation.");
                Require(vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0,
                    "the URL does not route to local compiler navigation");
                ClickAt(sourceColumn, mod);
                WaitFor(() => vm.ActiveInspectorFile is { LineRange: "12", Column: null } file && file.FullPath == path &&
                    vm.InspectorFileLines.Any(line => line.IsTarget && line.Number == 12 && line.Text == "// terminal line 12"),
                    "the adjacent compiler source still opens the owned checkout file at line 12 without its printed period");
                Require(launched.Select(item => item.AbsoluteUri).SequenceEqual([url]) && vm.OpenFiles.Count == 1,
                    "the local source does not dispatch a browser launch");

                // The URL and its columns are unchanged, but the painted
                // row's surrounding text is different between press and release.
                const string updated = "(https://example.com/docs); ./src/main.ts:12.";
                // Use separated cells for separate gestures, not OS double-clicks.
                Down(6, mod);
                tab.ScreenBuffer.FeedText("\u001b[1;1H" + updated);
                Pump(100);
                Require(FirstRow(tab, updated.Length) == updated, "the owned VT row really changed underneath the held button");
                Up(6, mod);
                Require(launched.Count == 1, "a replaced printed row does not inherit the old press");
                ClickAt(12, mod);
                Require(launched.Select(item => item.AbsoluteUri).SequenceEqual([url, url]), "a fresh click can launch the current row");

                Down(18, mod);
                vm.SelectTerminalCommand.Execute(other);
                Pump(120);
                Require(ReferenceEquals(canvas.Session, other) && FirstRow(other, output.Length) == output,
                    "the pointer is now above an identical URI in another owned terminal");
                Up(18, mod);
                Require(launched.Count == 2, "releasing a captured click in another terminal cannot dispatch a link");
                ClickAt(9, mod);
                Require(launched.Select(item => item.AbsoluteUri).SequenceEqual([url, url, url]) &&
                    vm.ActiveInspectorFile?.FullPath == path && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                    store.ReadComposerQueue().Count == 0 && tab.WorkingDirectory is null && other.WorkingDirectory is null,
                    "only fresh authorized terminal clicks reach the local sink, without shell, browser, network or send");
                // Key release retires the held gesture even if the user
                // presses the same modifier again before mouse-up.
                var key = OperatingSystem.IsMacOS() ? Key.LWin : Key.LeftCtrl;
                var physicalKey = OperatingSystem.IsMacOS() ? PhysicalKey.MetaLeft : PhysicalKey.ControlLeft;
                window.KeyPress(key, mod, physicalKey, null);
                Down(16, mod);
                window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
                Pump(60);
                window.KeyPress(key, mod, physicalKey, null);
                Up(16, mod);
                Require(launched.Count == 3, "re-pressing the modifier cannot resurrect a held printed-link gesture");
                ClickAt(10, mod);
                window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
                Require(launched.Count == 4 && launched[^1].AbsoluteUri == url,
                    "a fresh primary-modifier gesture can still open the unchanged URL");

                // The raw token touches the right margin before the renderer
                // strips its periods. Appending a normal cell forces real VT
                // autowrap, not an authored newline.
                const string dots = url + "...";
                var viewport = other.ScreenBuffer.GetSnapshot(0);
                Require(viewport.Rows > 4 && viewport.Columns > dots.Length + 12,
                    "the real terminal fits the margin fixture and following row");
                var padding = viewport.Columns - dots.Length;
                other.ScreenBuffer.FeedText("\u001b[4;1H" + new string(' ', padding) + dots + "x");
                Pump(100);
                var wrapped = other.ScreenBuffer.GetSnapshot(0);
                Require(wrapped.Columns == viewport.Columns &&
                    new string(wrapped.Lines[3].Select(cell => cell.Char).ToArray()) == new string(' ', padding) + dots &&
                    wrapped.Lines[4][0].Char == 'x',
                    "the complete raw token including all three dots reaches the right margin and wraps the next character");
                Down(padding + 8, mod, row: 3);
                Up(padding + 8, mod, row: 3);
                Require(launched.Count == 4 && vm.ActiveInspectorFile?.FullPath == path,
                    "trimming sentence punctuation must not turn a wrapped raw token into a launchable prefix");
                Console.WriteLine("Native terminal link: exact URL and compiler line; stale row, session, key and wrapping denied.");

                Point Cell(int col, int row) => canvas.TranslatePoint(new Point(14 + (col + .5) * width, 10 + (row + .5) * height), window)
                    ?? throw new InvalidOperationException("Missing owned terminal canvas coordinates.");

                void Down(int col, RawInputModifiers modifiers, int row = 0)
                {
                    var point = Cell(col, row);
                    Require(ReferenceEquals(window.InputHitTest(point), canvas), "the native terminal owns the pointer hit");
                    window.MouseMove(point, modifiers);
                    window.MouseDown(point, MouseButton.Left, modifiers);
                }

                void Up(int col, RawInputModifiers modifiers, int row = 0)
                {
                    window.MouseUp(Cell(col, row), MouseButton.Left, modifiers);
                    Pump(80);
                }

                void ClickAt(int col, RawInputModifiers modifiers)
                {
                    Down(col, modifiers);
                    Up(col, modifiers);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally { fixture.Delete(recursive: true); }

        static string FirstRow(TerminalTab tab, int length) =>
            new(tab.ScreenBuffer.GetSnapshot(0).Lines[0].Take(length).Select(cell => cell.Char).ToArray());
    }
}
