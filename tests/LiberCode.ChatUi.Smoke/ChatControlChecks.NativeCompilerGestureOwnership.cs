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
    // Existing native compiler path authority only. The two old-red selectors
    // separately prove stale redraw and retired primary modifier gestures.
    internal static void NativeCompilerGestureOwnership(bool redraw, bool unrelatedFeed = false, bool expectPreviousUnrelatedNavigation = false)
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string control = "./control.go:2:1: error fixture";
        const string target = "./target.go:3:2: error fixture";
        const string controlText = "// control first\n// control owned\n";
        const string targetText = "// target first\n// target second\n// target owned\n";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var controlPath = Path.Combine(checkout.FullName, "control.go");
        var targetPath = Path.Combine(checkout.FullName, "target.go");
        File.WriteAllText(controlPath, controlText); File.WriteAllText(targetPath, targetText);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        const string project = "native-compiler-gesture-owner";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Compiler gesture owner", Selection);
        const string draft = "Keep this unsent native draft.";
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var route = typeof(MainWindowViewModel).GetMethod("CurrentInteractiveTerminalRoute", hidden)!.Invoke(vm, [])
            ?? throw new InvalidOperationException("Missing existing local terminal route.");
        using var tab = new TerminalTab("compiler-gesture", "Inert compiler output", "");
        typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(tab, route);
        vm.Terminals.Add(tab); vm.ActiveTerminal = tab; vm.IsTerminalOpen = true;
        var drawer = new TerminalDrawer { DataContext = vm };
        var window = new Window { Width = 850, Height = 420, Content = drawer };
        var browser = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, browser.Add);
        try
        {
            window.Show(); window.Activate();
            tab.ScreenBuffer.FeedText(control + "\r\n" + target);
            Pump(150);
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            var key = OperatingSystem.IsMacOS() ? Key.LWin : Key.LeftCtrl;
            var physical = OperatingSystem.IsMacOS() ? PhysicalKey.MetaLeft : PhysicalKey.ControlLeft;
            var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
            var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
            var navigation = typeof(MainWindowViewModel).GetField("_terminalCompilerNavigation", hidden)!;
            int Requests() => (int)navigation.GetValue(vm)!;
            string Row(int row, int length) => new(tab.ScreenBuffer.GetSnapshot(0).Lines[row].Take(length).Select(cell => cell.Char).ToArray());
            bool ControlOpen() => vm.ActiveInspectorFile is { LineRange: "2", Column: 1 } own && own.FullPath == controlPath &&
                vm.InspectorFileLines.Any(line => line.IsTarget && line.Number == 2 && line.Text == "// control owned");
            bool TargetOpen() => vm.ActiveInspectorFile is { LineRange: "3", Column: 2 } own && own.FullPath == targetPath &&
                vm.InspectorFileLines.Any(line => line.IsTarget && line.Number == 3 && line.Text == "// target owned");
            bool Inert() => browser.Count == 0 && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerDraft(thread.ThreadId) == draft && store.ReadComposerQueue().Count == 0 && vm.ComposerText == draft &&
                File.ReadAllText(controlPath) == controlText && File.ReadAllText(targetPath) == targetText &&
                typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab) is null &&
                typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null && tab.WorkingDirectory is null;
            Require(window.IsActive && ReferenceEquals(canvas.Session, tab) && canvas.Focus() &&
                Row(0, control.Length) == control && Row(1, target.Length) == target &&
                TerminalCompilerLink.AtCell(tab.ScreenBuffer.GetSourceLocationSnapshot(0), (1, 5)) is
                    { Path: "./target.go", Line: 3, Column: 2, IsWrappedLocalDiagnostic: false } && Inert(),
                "actual owned inert terminal displays both exact ordinary local compiler diagnostics");
            PressModifier(); Click(0, 5); ReleaseModifier();
            WaitFor(ControlOpen, "ordinary control click really navigates an existing local file at line and column");
            Require(vm.OpenFiles.Count == 1 && Inert(), "control proves the exact existing inspector and path route");
            var before = Requests();
            PressModifier(); Down(1, 5);
            if (unrelatedFeed)
            {
                // A different visible row receives actual output while the
                // original source row and hit remain exactly unchanged.
                const string background = "unrelated background output";
                tab.ScreenBuffer.FeedText("\u001b[3;1H" + background);
                Pump(90);
                Require(Row(0, control.Length) == control && Row(1, target.Length) == target &&
                    Row(2, background.Length) == background && ControlOpen() && Requests() == before &&
                    TerminalCompilerLink.AtCell(tab.ScreenBuffer.GetSourceLocationSnapshot(0), (1, 5)) is
                        { Path: "./target.go", Line: 3, Column: 2, IsWrappedLocalDiagnostic: false },
                    "intervening feed changes only a different visible row and leaves exact pressed compiler hit unchanged");
            }
            else if (redraw)
            {
                // Erase and rewrite just this row in place, preserving its
                // exact painted characters, not a different link or scroll.
                tab.ScreenBuffer.FeedText("\u001b[2;1H\u001b[2K" + target);
                Pump(90);
                Require(Row(1, target.Length) == target && ControlOpen() && Requests() == before &&
                    ReferenceEquals(canvas.Session, tab), "real same-row erase/repaint retains the exact glyphs with held pointer");
            }
            else
            {
                ReleaseModifier(); Pump(45); PressModifier();
                Require(Row(1, target.Length) == target && ControlOpen() && Requests() == before,
                    "real modifier release and re-press occur during the same held pointer gesture");
            }
            Console.WriteLine("native compiler gesture preflight: proven ordinary file navigation, exact held source cell and real " +
                (unrelatedFeed ? "unrelated-row feed" : redraw ? "same-row redraw" : "primary modifier release/repress"));
            Up(1, 5); ReleaseModifier();
            if (Requests() != before)
                WaitFor(TargetOpen, "unexpected retired compiler click actually opened the owned local target");
            if (expectPreviousUnrelatedNavigation)
            {
                Require(unrelatedFeed && Requests() == before + 1 && TargetOpen() && vm.OpenFiles.Count == 2 && Inert(),
                    "old ordinary compiler gesture still navigates despite different-row intervening output");
                Console.WriteLine("native compiler prior policy accepted: unrelated-row feed did not retire held click");
                return;
            }
            Require(Requests() == before && ControlOpen() && vm.OpenFiles.Count == 1 && Inert(), unrelatedFeed
                ? "native compiler conservative policy: intervening output elsewhere retires the held click"
                : redraw
                ? "native compiler redraw gesture red: identical repaint cannot activate the retired compiler click"
                : "native compiler modifier gesture red: re-press cannot resurrect retired compiler click");
            // A new explicit click remains valid, not a permanent disable.
            PressModifier(); Click(1, 5); ReleaseModifier();
            WaitFor(TargetOpen, "fresh explicit mod-click still opens exact owned target line and column");
            Require(Requests() == before + 1 && vm.OpenFiles.Count == 2 && Inert(),
                "only a fresh exact gesture navigates; source/draft and no-transport invariants preserved");
            Console.WriteLine("native compiler gesture accepted: " + (unrelatedFeed ? "unrelated-row feed" : redraw ? "same-row redraw" : "modifier release/repress") +
                " retires only old click; fresh exact local source navigation still works");

            Point Cell(int row, int col)
            {
                var at = canvas.TranslatePoint(new Point(14 + (col + .5) * width, 10 + (row + .5) * height), window)
                    ?? throw new InvalidOperationException("Missing actual compiler cell.");
                Require(ReferenceEquals(window.InputHitTest(at), canvas), "mounted terminal physically owns source cell");
                return at;
            }
            void PressModifier() => window.KeyPress(key, mod, physical, null);
            void ReleaseModifier() => window.KeyRelease(key, RawInputModifiers.None, physical, null);
            void Down(int row, int col)
            {
                var at = Cell(row, col); window.MouseMove(at, mod); window.MouseDown(at, MouseButton.Left, mod);
            }
            void Up(int row, int col) { window.MouseUp(Cell(row, col), MouseButton.Left, mod); Pump(550); }
            void Click(int row, int col) { Down(row, col); Up(row, col); }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
