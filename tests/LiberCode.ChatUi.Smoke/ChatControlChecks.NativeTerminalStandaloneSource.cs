using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ghostty/surface.test.ts:479. Real owned native source navigation,
    // without a shell, external launch, provider, or browser validation service.
    internal static void NativeTerminalStandaloneSource()
    {
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string control = "./control.ts:2:1";
        const string relative = "src/main.ts";
        const string missing = "src/missing.ts";
        const string linked = "src/linked.ts";
        const string retire = "src/retired.ts";
        const string raw = "// actual source\nlet x = 1;\n";
        const string controlText = "// control first\n// control second\n";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout");
        var dir = root.CreateSubdirectory("src");
        var target = Path.Combine(dir.FullName, "main.ts");
        var retiredPath = Path.Combine(dir.FullName, "retired.ts");
        var controlPath = Path.Combine(root.FullName, "control.ts");
        var outside = Path.Combine(fixture.Root.FullName, "outside.ts");
        File.WriteAllText(target, raw);
        File.WriteAllText(retiredPath, "// should not open");
        File.WriteAllText(controlPath, controlText);
        File.WriteAllText(outside, "// outside");
        File.CreateSymbolicLink(Path.Combine(dir.FullName, "linked.ts"), outside);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        const string project = "standalone-source-fixture";
        const string draft = "Preserve unsent editor input.";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root.FullName);
        var thread = store.CreateThread(project, "Fixture", "Terminal standalone source", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var route = typeof(MainWindowViewModel).GetMethod("CurrentInteractiveTerminalRoute", hidden)!.Invoke(vm, [])
            ?? throw new InvalidOperationException("Missing real local route.");
        using var tab = new TerminalTab("standalone", "Inert source display", "");
        typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(tab, route);
        vm.Terminals.Add(tab); vm.ActiveTerminal = tab; vm.IsTerminalOpen = true;
        var drawer = new TerminalDrawer { DataContext = vm };
        var window = new Window { Width = 850, Height = 420, Content = drawer };
        var browser = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, browser.Add);
        try
        {
            window.Show(); window.Activate();
            Pump(150);
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
            var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
            var navigation = typeof(MainWindowViewModel).GetField("_terminalCompilerNavigation", hidden)!;
            int Requests() => (int)navigation.GetValue(vm)!;
            bool ControlOpen() => vm.ActiveInspectorFile is { LineRange: "2", Column: 1 } item &&
                item.FullPath == controlPath && vm.InspectorFileLines.Any(line => line.IsTarget &&
                    line.Number == 2 && line.Text == "// control second");
            bool TargetOpen() => vm.ActiveInspectorFile is { LineRange: null, Column: null } item &&
                item.FullPath == target && vm.InspectorFileText.Contains("// actual source", StringComparison.Ordinal) &&
                vm.InspectorFileLines.Any(line => !line.IsTarget && line.Number == 1 && line.Text == "// actual source");
            bool Inert() => browser.Count == 0 && store.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                store.ReadComposerDraft(thread.ThreadId) == draft && store.ReadComposerQueue().Count == 0 &&
                vm.ComposerText == draft && File.ReadAllText(target) == raw &&
                File.ReadAllText(retiredPath) == "// should not open" &&
                File.ReadAllText(controlPath) == controlText && File.ReadAllText(outside) == "// outside" &&
                typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab) is null &&
                typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null && tab.WorkingDirectory is null;
            void Paint(string first, string second)
            {
                tab.ScreenBuffer.FeedText("\u001b[2J\u001b[H" + first + "\r\n" + second);
                Pump(100);
                var frame = tab.ScreenBuffer.GetSourceLocationSnapshot(0);
                Require(frame.Columns > Math.Max(first.Length, second.Length) + 1 &&
                    frame.KnownHardDiagnosticRows.Count == frame.Lines.Length &&
                    frame.KnownHardDiagnosticRows[0] && frame.KnownHardDiagnosticRows[1] &&
                    !TerminalLogicalLink.IsSoftWrapped(frame, 0) && !TerminalLogicalLink.IsSoftWrapped(frame, 1) &&
                    new string(frame.Lines[0].Take(first.Length).Select(cell => cell.Char).ToArray()) == first &&
                    new string(frame.Lines[1].Take(second.Length).Select(cell => cell.Char).ToArray()) == second,
                    "actual hard source rows exactly fit the mounted native grid with padding");
            }
            Point Cell(int row, int col)
            {
                var at = canvas.TranslatePoint(new Point(14 + (col + .5) * width, 10 + (row + .5) * height), window)
                    ?? throw new InvalidOperationException("Missing source hit cell.");
                Require(ReferenceEquals(window.InputHitTest(at), canvas), "the mounted terminal physically owns each hit");
                return at;
            }
            const RawInputModifiers mod = RawInputModifiers.Control;
            void PressModifier() => window.KeyPress(Key.LeftCtrl, mod, PhysicalKey.ControlLeft, null);
            void ReleaseModifier() => window.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            void Click(int row, int col, bool modified)
            {
                var at = Cell(row, col);
                var modifiers = modified ? mod : RawInputModifiers.None;
                if (modified) PressModifier();
                // No wait for hover: immediately use the current physical cell.
                window.MouseMove(at, modifiers);
                window.MouseDown(at, MouseButton.Left, modifiers);
                window.MouseUp(at, MouseButton.Left, modifiers);
                if (modified) ReleaseModifier();
                Pump(300);
            }
            Require(window.IsActive && ReferenceEquals(canvas.Session, tab) && canvas.Focus() && Inert(),
                "the actual focused native workspace has the inert local terminal and exact draft");
            Paint(control, relative);
            Click(0, 4, modified: true);
            WaitFor(ControlOpen, "known numbered compiler location really opens through the existing local verifier");
            Require(vm.OpenFiles.Count == 1 && Inert(), "the real control proves file authority before the new behavior");
            Click(1, 4, modified: false);
            Require(ControlOpen() && vm.OpenFiles.Count == 1, "ordinary click remains selection, not new source navigation");

            Paint(missing, linked);
            Click(0, 5, modified: true);
            Click(1, 5, modified: true);
            Require(ControlOpen() && vm.OpenFiles.Count == 1 && Inert(),
                "nonexistent relative file and outward symlink never open or replace the inspector");

            Paint("../outside.ts", "see src/main.ts");
            Click(0, 5, modified: true);
            Click(1, 7, modified: true);
            Require(ControlOpen() && vm.OpenFiles.Count == 1 && Inert(),
                "traversal and prose suffixes cannot be reinterpreted as a standalone path");

            // A combining mark is physically visible but not represented by
            // AddressChar. It must never alias an ordinary on-disk filename,
            // even when the base characters or padding are otherwise exact.
            tab.ScreenBuffer.FeedText("\u001b[2J\u001b[H" + relative + "\u0301\r\n" + relative + " \u0301");
            Pump(100);
            var marked = tab.ScreenBuffer.GetSourceLocationSnapshot(0);
            Require(marked.Columns > relative.Length + 2 &&
                marked.KnownHardDiagnosticRows.Count == marked.Lines.Length &&
                marked.KnownHardDiagnosticRows[0] && marked.KnownHardDiagnosticRows[1] &&
                !TerminalLogicalLink.IsSoftWrapped(marked, 0) && !TerminalLogicalLink.IsSoftWrapped(marked, 1) &&
                new string(marked.Lines[0].Take(relative.Length).Select(cell => cell.Char).ToArray()) == relative &&
                new string(marked.Lines[1].Take(relative.Length).Select(cell => cell.Char).ToArray()) == relative &&
                marked.Lines[0][relative.Length - 1].CombiningSuffix == "\u0301" &&
                marked.Lines[1][relative.Length].Char == ' ' &&
                marked.Lines[1][relative.Length].CombiningSuffix is null &&
                marked.Lines[1][relative.Length + 1].Char == '\u0301',
                "actual VT hard rows preserve combining suffix on the token and a mark after its space");
            var beforeMarked = Requests();
            Click(0, 5, modified: true);
            Click(1, 5, modified: true);
            Require(Requests() == beforeMarked && ControlOpen() && vm.OpenFiles.Count == 1 && Inert(),
                "the two physically hit combining-mark rows cannot alias the ordinary checkout file");
            Console.WriteLine("native standalone combining suffix refused: actual hard VT token suffix and visible mark after space, no physical click navigation request");

            var columns = tab.ScreenBuffer.GetSourceLocationSnapshot(0).Columns;
            tab.ScreenBuffer.FeedText("\u001b[2J\u001b[H/" + new string('x', columns - 1) + relative);
            Pump(100);
            var wrapped = tab.ScreenBuffer.GetSourceLocationSnapshot(0);
            Require(TerminalLogicalLink.IsSoftWrapped(wrapped, 1) &&
                new string(wrapped.Lines[1].Take(relative.Length).Select(cell => cell.Char).ToArray()) == relative,
                "foreign absolute path really wraps into an otherwise matching checkout-relative suffix");
            Click(1, 5, modified: true);
            Require(ControlOpen() && vm.OpenFiles.Count == 1 && Inert(),
                "an actual wrapped relative-looking suffix cannot open the checkout file");

            Paint(control, relative);
            Click(1, relative.Length, modified: true);
            Require(ControlOpen() && vm.OpenFiles.Count == 1, "padding is outside the exact file span");
            var beforeDrag = Requests();
            PressModifier();
            var begin = Cell(1, 3); var moved = Cell(1, 9);
            window.MouseMove(begin, mod);
            window.MouseDown(begin, MouseButton.Left, mod);
            window.MouseMove(moved, mod | RawInputModifiers.LeftMouseButton);
            window.MouseUp(moved, MouseButton.Left, mod);
            ReleaseModifier();
            Pump(220);
            Require(Requests() == beforeDrag && ControlOpen() && vm.OpenFiles.Count == 1,
                "actual drag retires the standalone path gesture");
            // Move away and make a distinct new quick click (no confirmed hover).
            window.MouseMove(Cell(0, 0));
            Pump(550);
            var beforeQuick = Requests();
            var quick = Cell(1, 7);
            PressModifier();
            window.MouseMove(quick, mod);
            Require(!string.Equals(canvas.Cursor?.ToString(), StandardCursorType.Hand.ToString(), StringComparison.Ordinal) &&
                ControlOpen() && Requests() == beforeQuick,
                "the fresh click begins before any asynchronously confirmed hover");
            Console.WriteLine("native standalone source quick click preflight: exact local control preview, hard source row, refused missing/link/traversal/prose/wrapped/padding, real drag, hover not confirmed");
            window.MouseDown(quick, MouseButton.Left, mod);
            window.MouseUp(quick, MouseButton.Left, mod);
            ReleaseModifier();
            WaitFor(TargetOpen, "native standalone relative source quick click red: existing src/main.ts opens without waiting for hover or inventing a line");
            Require(Requests() == beforeQuick + 1 && vm.OpenFiles.Count == 2 && canvas.IsFocused && Inert(),
                "exactly one local source preview was added; terminal ownership, draft and no-transport invariants remain");

            // The same fixture runs unmodified on OLD and reaches the earlier
            // genuine behavior-red assertion. Only after the positive product
            // behavior is proved do we inspect its real cancellable navigation
            // receipt; no synthetic verifier or second independent call.
            var receipt = typeof(TerminalCanvas).GetField("_standaloneCompilerNavigation", hidden)
                ?? throw new InvalidOperationException("Missing scoped standalone navigation receipt.");
            var visibilityWatch = typeof(TerminalCanvas).GetField("_standaloneVisibilityAncestors", hidden)
                ?? throw new InvalidOperationException("Missing scoped public ancestor visibility watch.");
            Visual[] Watched() => (Visual[])visibilityWatch.GetValue(canvas)!;
            Paint(missing, linked);
            AwaitNegative(0, missing);
            AwaitNegative(1, linked);

            // A distinct existing file would open on this same guarded route.
            // Retire the pending click physically, before allowing dispatcher
            // work to finish; the captured task must report retirement.
            Paint(retire, relative);
            var beforeRetire = Requests();
            var retired = BeginStandalone(0, 5, beforeContinuation: pending =>
            {
                Require(!pending.IsCompleted && Requests() == beforeRetire + 1 && TargetOpen(),
                    "a physical standalone click is actually pending on the current local route");
                var plain = Cell(1, 4);
                var pressed = false;
                void ObserveOrdinaryPress(object? sender, PointerPressedEventArgs e)
                {
                    if (ReferenceEquals(e.Source, canvas) && e.KeyModifiers == KeyModifiers.None &&
                        e.GetCurrentPoint(canvas).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed &&
                        SamePhysicalPoint(e.GetPosition(window), plain))
                        pressed = true;
                }
                window.AddHandler(InputElement.PointerPressedEvent, ObserveOrdinaryPress,
                    RoutingStrategies.Bubble, handledEventsToo: true);
                try
                {
                    // The public HeadlessWindowExtensions run dispatcher jobs
                    // both before and after platform input. Here, inside the
                    // first actual routed release, deliver the second real
                    // raw mouse events through the SAME mounted Headless
                    // platform implementation, without the helper's pump.
                    RawHeadlessInput("MouseDown", [typeof(Point), typeof(MouseButton), typeof(RawInputModifiers)],
                        [plain, MouseButton.Left, RawInputModifiers.None]);
                    Require(pressed && !pending.IsCompleted && receipt.GetValue(canvas) is null &&
                        Watched().Length == 0 && Requests() == beforeRetire + 1 && TargetOpen(),
                        "the actual second ordinary pointer press retires the exact pending visit before dispatcher continuation");
                    RawHeadlessInput("MouseUp", [typeof(Point), typeof(MouseButton), typeof(RawInputModifiers)],
                        [plain, MouseButton.Left, RawInputModifiers.None]);
                }
                finally { window.RemoveHandler(InputElement.PointerPressedEvent, ObserveOrdinaryPress); }
                Require(!pending.IsCompleted && TargetOpen() && Inert(),
                    "the nested raw ordinary press/release finishes before the pending continuation without external effects");
                Console.WriteLine("native standalone pending physical release hook: actual superseding ordinary press retired the pending receipt before dispatch resumed");
            });
            WaitFor(() => retired.IsCompleted && Watched().Length == 0,
                "the retired standalone metadata task really settled and its visual observers were removed");
            Require(retired.IsCompletedSuccessfully && retired.Result is null && Requests() == beforeRetire + 1 &&
                TargetOpen() && vm.OpenFiles.Count == 2 && Inert(),
                "a newer actual ordinary pointer visit cancels the exact pending navigation, without a late source tab");
            // Hide/show the ACTUAL ancestor drawer without altering the
            // canvas, bound terminal or DataContext. Both visibility changes
            // occur on the owning dispatcher while the same task is pending.
            // A predicate checked only after the await would see the same
            // visible owner again (ABA) and incorrectly allow navigation.
            Pump(550);
            Paint(retire, relative);
            Require(canvas.Focus() && canvas.IsEffectivelyVisible && ReferenceEquals(canvas.DataContext, vm) &&
                ReferenceEquals(TopLevel.GetTopLevel(canvas), window), "the same live mounted drawer has returned to its normal state");
            var beforeHide = Requests();
            var hiddenVisit = BeginStandalone(0, 5, beforeContinuation: pending =>
            {
                Require(!pending.IsCompleted && Requests() == beforeHide + 1 && TargetOpen(),
                    "a second distinct existing-file visit is pending before actual ancestor visibility changes");
                drawer.IsVisible = false;
                Require(!canvas.IsEffectivelyVisible && canvas.IsVisible && ReferenceEquals(canvas.Session, tab) &&
                    ReferenceEquals(canvas.DataContext, vm) && ReferenceEquals(TopLevel.GetTopLevel(canvas), window),
                    "the actual ancestor hides the same attached canvas, not a rebind or local IsVisible assignment");
                drawer.IsVisible = true;
                Require(!pending.IsCompleted && receipt.GetValue(canvas) is null && Watched().Length == 0 &&
                    canvas.IsEffectivelyVisible && canvas.IsVisible && ReferenceEquals(canvas.Session, tab) && ReferenceEquals(canvas.DataContext, vm) &&
                    ReferenceEquals(TopLevel.GetTopLevel(canvas), window),
                    "the exact same canvas and terminal are visible again while that task is still pending");
                Console.WriteLine("native standalone pending physical release hook: actual ancestor hide/show retired the pending receipt before dispatch resumed");
            });
            WaitFor(() => hiddenVisit.IsCompleted, "the exact hidden-then-shown navigation task really settled");
            Require(hiddenVisit.IsCompletedSuccessfully && hiddenVisit.Result is null && Requests() == beforeHide + 1 &&
                TargetOpen() && vm.OpenFiles.Count == 2 && Inert(),
                "effective visibility ABA retires the pending verification with no late source navigation");
            Console.WriteLine("native standalone source quick click accepted: actual completed missing/symlink verification, canceled superseded and hidden-then-shown visits, traversal/prose/drag refused, exact unnumbered checkout file");

            void AwaitNegative(int row, string relativePath)
            {
                var link = TerminalCompilerLink.AtCell(tab.ScreenBuffer.GetSourceLocationSnapshot(0), (row, 5));
                Require(link is { Line: null, Column: null } && link.Path == relativePath &&
                    global::LiberCode.Core.Preview.WorkspaceFilePreviewRoute.Resolve(link.Path, root.FullName, [root.FullName]).Kind == WorkspaceFilePreviewKind.File,
                    "negative physical row has an actual standalone lexical hit and eligible scoped file route");
                var beforeNegative = Requests();
                var pending = BeginStandalone(row, 5, requirePending: false);
                Require(Requests() == beforeNegative + 1 && TargetOpen(),
                    "negative standalone click entered exactly one real verification route");
                WaitFor(() => pending.IsCompleted && Watched().Length == 0,
                    "the exact physical click verification completed and removed its visual observers before any later pointer press");
                Require(pending.IsCompletedSuccessfully && pending.Result == false && Requests() == beforeNegative + 1 &&
                    TargetOpen() && vm.OpenFiles.Count == 2 && Inert(),
                    "the actual current scoped verifier refused the missing/outward symlink, not merely a superseded gesture");
            }

            static bool SamePhysicalPoint(Point actual, Point expected) =>
                Math.Abs(actual.X - expected.X) < .5 && Math.Abs(actual.Y - expected.Y) < .5;

            void RawHeadlessInput(string name, Type[] parameters, object?[] arguments)
            {
                var platform = window.PlatformImpl ?? throw new InvalidOperationException("Missing mounted Headless platform.");
                var headless = platform.GetType().GetInterfaces().SingleOrDefault(type =>
                    type.FullName == "Avalonia.Headless.IHeadlessWindow")
                    ?? throw new InvalidOperationException("Missing exact mounted Headless input interface.");
                var method = headless.GetMethod(name, parameters)
                    ?? throw new InvalidOperationException($"Missing real Headless platform {name} input.");
                // Invoke only the Headless input backend, never a product
                // terminal handler or verifier. Normal platform RawInput
                // routes through the real mounted window and pointer device.
                method.Invoke(platform, arguments);
            }

            Task<bool?> BeginStandalone(int row, int col, bool requirePending = true,
                Action<Task<bool?>>? beforeContinuation = null)
            {
                var at = Cell(row, col);
                Require(requirePending == (beforeContinuation is not null),
                    "only lifecycle fixtures require a real in-release pending action");
                PressModifier();
                window.MouseMove(at, mod);
                window.MouseDown(at, MouseButton.Left, mod);
                Task<bool?>? observed = null;
                void ObserveRelease(object? sender, PointerReleasedEventArgs e)
                {
                    // Window bubble runs after the original canvas class
                    // handler starts its exact task but before the Headless
                    // MouseUp helper can run dispatcher continuation jobs.
                    if (observed is not null) return; // nested ordinary release
                    Require(ReferenceEquals(e.Source, canvas) &&
                        e.InitialPressMouseButton == MouseButton.Left && e.KeyModifiers == KeyModifiers.Control &&
                        SamePhysicalPoint(e.GetPosition(window), at) && ReferenceEquals(window.InputHitTest(at), canvas),
                        "lifecycle witness is the actual original captured source release bubbling through its mounted window");
                    observed = CaptureStandalone(requirePending: true);
                    // Use the same raw platform key event without the
                    // Headless extension's dispatcher pump; the standalone
                    // task (not its ended held press) must still be live.
                    RawHeadlessInput("KeyRelease", [typeof(Key), typeof(RawInputModifiers), typeof(PhysicalKey), typeof(string)],
                        [Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null]);
                    Require(!observed.IsCompleted && Watched().Length > 0,
                        "actual modifier release after the source click does not retire its pending verification");
                    beforeContinuation!(observed);
                }
                if (requirePending)
                    window.AddHandler(InputElement.PointerReleasedEvent, ObserveRelease,
                        RoutingStrategies.Bubble, handledEventsToo: true);
                try { window.MouseUp(at, MouseButton.Left, mod); }
                finally
                {
                    if (requirePending)
                        window.RemoveHandler(InputElement.PointerReleasedEvent, ObserveRelease);
                }
                if (requirePending)
                    return observed ?? throw new InvalidOperationException("The actual source release never reached the post-canvas lifecycle witness.");
                var task = CaptureStandalone(requirePending: false);
                ReleaseModifier();
                return task;
            }

            Task<bool?> CaptureStandalone(bool requirePending)
            {
                var visit = receipt.GetValue(canvas)
                    ?? throw new InvalidOperationException("No exact standalone navigation receipt after actual pointer release.");
                var task = visit.GetType().GetProperty("Completion")?.GetValue(visit) as Task<bool?>
                    ?? throw new InvalidOperationException("Missing actual standalone verification completion.");
                var watched = Watched();
                var completed = task.IsCompleted;
                var ownsCanvas = watched.Any(item => ReferenceEquals(item, canvas));
                var ownsDrawer = watched.Any(item => ReferenceEquals(item, drawer));
                var ownsWindow = watched.Any(item => ReferenceEquals(item, window));
                if (completed && !requirePending)
                {
                    Require(watched.Length == 0 && task.IsCompletedSuccessfully && task.Result == false,
                        $"fast negative physical visit already completed with actual refusal and cleared observers: " +
                        $"status={task.Status}, watches={watched.Length}, request={Requests()}");
                }
                else
                {
                    Require(!completed && watched.Length > 0 && ownsCanvas && ownsDrawer && ownsWindow,
                        $"the pending physical visit really observes the exact canvas and mounted ancestor chain: " +
                        $"requirePending={requirePending}, status={task.Status}, watches={watched.Length}, " +
                        $"canvas={ownsCanvas}, drawer={ownsDrawer}, window={ownsWindow}, " +
                        $"visuals={string.Join(",", watched.Select(item => item.GetType().Name))}");
                }
                return task;
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
