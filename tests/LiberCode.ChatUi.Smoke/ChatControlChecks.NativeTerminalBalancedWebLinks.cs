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
    // Frozen terminal-links.test.ts:76,85, exact printed URL and cell boundaries.
    // The only launch destination is the owned window's private inert receipt sink.
    internal static void NativeTerminalBalancedWebLinks()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string dune = "https://example.com/wiki/Dune_(2021)";
        const string label = "https://example.com/?q[0]=1";
        const string destination = "https://example.com/wiki/Foo_(bar)";
        const string first = "see " + dune;
        const string second = "[see " + label + "](" + destination + ")";
        const int duneStart = 4, labelStart = 5;
        int destinationStart = 7 + label.Length;
        int duneEnd = duneStart + dune.Length, labelEnd = labelStart + label.Length;
        int destinationEnd = destinationStart + destination.Length;
        Require(duneEnd == first.Length && destinationEnd == second.Length - 1,
            "the precise frozen source offsets match the literal terminal rows");
        var fixture = Directory.CreateTempSubdirectory("libercode-terminal-balanced-links-");
        try
        {
            var checkout = fixture.CreateSubdirectory("checkout");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:terminal-balanced-fixture", checkout.FullName);
            var thread = store.CreateThread("terminal-balanced-fixture", "Local", "Terminal balanced links", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var route = typeof(MainWindowViewModel).GetMethod("CurrentInteractiveTerminalRoute", hidden)!.Invoke(vm, [])
                ?? throw new InvalidOperationException("Missing local terminal route.");
            using var tab = new TerminalTab("balanced-link-sink", "Inert terminal output", "");
            typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(tab, route);
            vm.Terminals.Add(tab);
            vm.ActiveTerminal = tab;
            vm.IsTerminalOpen = true;
            var drawer = new TerminalDrawer { DataContext = vm };
            var window = new Window { Width = 1100, Height = 400, Content = drawer };
            var launched = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launched.Add);
            try
            {
                window.Show(); window.Activate();
                tab.ScreenBuffer.FeedText(first + "\r\n" + second);
                Pump(150);
                var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                var screen = tab.ScreenBuffer.GetSnapshot(0);
                var sourceScreen = tab.ScreenBuffer.GetSourceLocationSnapshot(0);
                Require(sourceScreen.Columns == screen.Columns && sourceScreen.Rows == screen.Rows &&
                    sourceScreen.Lines[0].SequenceEqual(screen.Lines[0]) &&
                    sourceScreen.Lines[1].SequenceEqual(screen.Lines[1]),
                    "actual source-location and painted snapshots contain the same complete frozen rows");
                Require(ReferenceEquals(canvas.Session, tab) && canvas.Focus() && screen.Columns > second.Length + 3 &&
                    new string(screen.Lines[0].Take(first.Length).Select(cell => cell.Char).ToArray()) == first &&
                    new string(screen.Lines[1].Take(second.Length).Select(cell => cell.Char).ToArray()) == second &&
                    !TerminalLogicalLink.IsSoftWrapped(screen, 0) && !TerminalLogicalLink.IsSoftWrapped(screen, 1),
                    "exact frozen printed rows fit in the same owned terminal, without a fake logical line or clipping");
                Require(typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab) is null &&
                    typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null &&
                    tab.WorkingDirectory is null, "no shell, PTY or provider transport is attached");

                // The actual native hit parser must keep every interior cell, not only
                // the first one, and must expose the precise frozen start/end boundaries.
                Exact(0, first.Length, [(duneStart, duneEnd, dune)]);
                Exact(1, second.Length, [(labelStart, labelEnd, label), (destinationStart, destinationEnd, destination)]);
                Console.WriteLine("native terminal balanced links preflight: exact frozen lexical ranges on two real painted terminal rows");

                foreach (var (row, col) in new[] { (0, duneStart), (1, labelStart), (1, destinationStart) })
                    ClickAt(col, row, RawInputModifiers.None);
                foreach (var (row, col) in new[] { (0, duneStart - 1), (0, duneEnd), (1, 0),
                    (1, labelStart - 1), (1, labelEnd), (1, labelEnd + 1), (1, destinationEnd), (1, destinationEnd + 1) })
                    ClickAt(col, row, mod);
                Require(launched.Count == 0 && vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0,
                    "unmodified clicks, prose, Markdown outer brackets and parentheses, and following padding are inert");

                var expected = new List<string>();
                foreach (var (row, col, raw) in new[] { (0, duneStart, dune), (0, duneEnd - 1, dune),
                    (1, labelStart, label), (1, labelStart + label.IndexOf('['), label),
                    (1, labelStart + label.IndexOf(']'), label), (1, labelEnd - 1, label),
                    (1, destinationStart, destination), (1, destinationEnd - 1, destination) })
                {
                    ClickAt(col, row, mod);
                    expected.Add(raw);
                    Require(launched.Select(item => item.OriginalString).SequenceEqual(expected),
                        "each real modifier gesture reaches the exact owned URI receipt, including its balanced interior punctuation");
                }
                Require(vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0 &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.ReadComposerQueue().Count == 0 &&
                    typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab) is null &&
                    typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null,
                    "the exact local URL sink did not open an inspector, launch a process, send a turn or queue input");
                Console.WriteLine("native terminal balanced links accepted: exact Dune, label and destination ranges, balanced delimiter cells and separate physical URL receipts; outer delimiters inert");

                void Exact(int row, int length, (int Start, int End, string Raw)[] ranges)
                {
                    for (var col = 0; col <= length; col++)
                    {
                        var match = TerminalPrintedWebLink.AtCell(screen, (row, col));
                        Require(TerminalCompilerLink.AtCell(sourceScreen, (row, col)) is null &&
                            TerminalPrintedPath.AtCell(screen, (row, col)) is null,
                            "no cell in either frozen web-URL row is also a compiler location or literal path candidate");
                        var range = ranges.SingleOrDefault(item => col >= item.Start && col < item.End);
                        if (range.Raw is null)
                            Require(match is null, "a cell outside the exact frozen range is not a printed web link");
                        else
                            Require(match is { } found && found.Start == range.Start && found.End == range.End &&
                                found.Uri.OriginalString == range.Raw && found.LogicalStart is null && found.LogicalEnd is null,
                                "every interior cell owns exactly its complete independent URL and lexical range");
                    }
                }

                void ClickAt(int col, int row, RawInputModifiers modifiers)
                {
                    var point = canvas.TranslatePoint(new Point(14 + (col + .5) * width, 10 + (row + .5) * height), window)
                        ?? throw new InvalidOperationException("Missing owned terminal canvas coordinates.");
                    Require(ReferenceEquals(window.InputHitTest(point), canvas), "the mounted terminal owns the actual physical cell hit");
                    window.MouseMove(point, modifiers);
                    window.MouseDown(point, MouseButton.Left, modifiers);
                    window.MouseUp(point, MouseButton.Left, modifiers);
                    // Separate boundary gestures from the platform double-click counter.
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
