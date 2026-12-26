using System.Reflection;
using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen DesktopWindow.test.ts:579. Actual native main layout and
    // independent SettingsWindow, not an embedded browser guest or OS DPI.
    internal static int NativeMainWorkspaceZoom(bool dark)
    {
        Require(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "dedicated offline native App workspace zoom fixture");
        using var fixture = new TempInspectorFindDirectory();
        var variables = new Dictionary<string, string>
        {
            ["HOME"] = "home", ["XDG_CONFIG_HOME"] = "config", ["XDG_CACHE_HOME"] = "cache",
            ["XDG_DATA_HOME"] = "data", ["XDG_STATE_HOME"] = "state", ["XDG_RUNTIME_DIR"] = "runtime",
            ["TMPDIR"] = "tmp"
        };
        var saved = variables.Keys.ToDictionary(key => key, key => Environment.GetEnvironmentVariable(key));
        try
        {
            foreach (var (key, name) in variables)
            {
                var path = fixture.Root.CreateSubdirectory(name).FullName;
                if (key == "XDG_RUNTIME_DIR")
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                Environment.SetEnvironmentVariable(key, path);
            }
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var home = Path.Combine(fixture.Root.FullName, "home");
            Require(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) == home,
                "actual App startup data belongs exclusively to this fixture");
            var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
            var file = Path.Combine(checkout, "README.md");
            File.WriteAllText(file, "Retain source\n");
            var database = Path.Combine(Directory.CreateDirectory(Path.Combine(home, ".libercode")).FullName, "libercode.db");
            const string project = "native-main-workspace-zoom", draft = "Keep this exact unsent draft", peerDraft = "Keep peer draft";
            string targetId, peerId;
            using (var seed = new SqliteOrchestrationEngine(database))
            {
                seed.WriteSetting("providers.configured", "[]");
                seed.WriteSetting("providers.enableUpdateChecks", "false");
                seed.WriteSetting("project.location:" + project, checkout);
                targetId = seed.CreateThread(project, "Fixture", "Zoom owner", Selection).ThreadId;
                peerId = seed.CreateThread(project, "Fixture", "Zoom peer", Selection).ThreadId;
                seed.WriteComposerDraft(targetId, draft);
                seed.WriteComposerDraft(peerId, peerDraft);
            }

            ExceptionDispatchInfo? failure = null;
            var exitCode = AppBuilder.Configure<App>().UseSkia().WithInterFont()
                .With(new FontManagerOptions { DefaultFamilyName = "DejaVu Sans" })
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .StartWithClassicDesktopLifetime([], desktop =>
                {
                    desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    desktop.Startup += (_, _) => Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            Require(ReferenceEquals(Application.Current?.ApplicationLifetime, desktop) &&
                                desktop.MainWindow is MainWindow { DataContext: MainWindowViewModel },
                                "actual classic App lifetime owns one main workspace window");
                            var main = (MainWindow)desktop.MainWindow!;
                            var vm = (MainWindowViewModel)main.DataContext!;
                            Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                            main.Width = 1440; main.Height = 840; main.Activate();
                            Require(vm.Providers.Count == 0, "no configured provider or network authority");
                            vm.SelectThreadCommand.Execute(vm.Threads.Single(thread => thread.ThreadId == targetId));
                            vm.IsSidebarOpen = true; vm.IsRightPanelOpen = false; vm.IsThreadDetailsOpen = false;
                            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                            var editor = main.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                            var sidebar = main.FindControl<WorkspaceSidebar>("Sidebar")!;
                            var toggle = main.FindControl<Button>("SidebarToggleButton")!;
                            var pane = main.FindControl<Grid>("PaneGrid")!;
                            var leftCaption = main.FindControl<Border>("LeftCaptionSpace")!;
                            var rightCaption = main.FindControl<Border>("RightCaptionSpace")!;
                            var handle = main.FindControl<Border>("SidebarResizeHandle")!;
                            var drawer = main.FindControl<TerminalDrawer>("Terminal")!;
                            WaitFor(() => main.IsActive && vm.ActiveThread?.ThreadId == targetId &&
                                editor.Text == draft && editor.IsEffectivelyVisible && sidebar.IsEffectivelyVisible &&
                                toggle.IsEffectivelyVisible && pane.Bounds.Width > 1000 && handle.IsEffectivelyVisible,
                                "actual original mounted workspace and independent owner draft");

                            // An inert exact registered local tab exercises the
                            // native terminal's actual viewport changes, without
                            // starting any shell, PTY, provider or external action.
                            var terminal = new TerminalTab("zoom-inert", "Zoom fixture", "Zoom viewport witness");
                            typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(terminal,
                                new ProjectActionRoute(project, targetId, checkout, null));
                            vm.Terminals.Add(terminal); vm.ActiveTerminal = terminal; vm.IsTerminalOpen = true;
                            TerminalCanvas? canvas = null;
                            WaitFor(() => (canvas = drawer.GetVisualDescendants().OfType<TerminalCanvas>()
                                .SingleOrDefault(control => control.IsEffectivelyVisible && ReferenceEquals(control.Session, terminal))) is
                                { Bounds: { Width: > 100, Height: > 80 } }, "actual mounted inert drawer terminal");
                            WaitFor(() => MainZoomNear(pane.RowDefinitions[2].Height.Value, drawer.DrawerHeight, .1) &&
                                pane.IsMeasureValid && pane.IsArrangeValid && editor.IsMeasureValid && editor.IsArrangeValid,
                                "actual terminal drawer animation reached its final pane extent and editor layout");
                            Require(Inert() && Original() && ContainsTerminalWitness(), "terminal and durable draft baseline");
                            MainZoomPhysicalEditorFocus(editor, main, "physical native composer focus");
                            MainZoomChord(main, Key.A, PhysicalKey.A, "a");
                            Require(editor.SelectionStart == 0 && editor.SelectionEnd == draft.Length || editor.SelectionEnd == 0 && editor.SelectionStart == draft.Length,
                                "actual native selection of exact unchanged draft");
                            var selectionStart = editor.SelectionStart;
                            var selectionEnd = editor.SelectionEnd;
                            var baseWidth = MainZoomPhysicalSize(toggle, main).Width;
                            var baseSidebar = MainZoomPhysicalSize(sidebar, main).Width;
                            var baseCaptionWidth = MainZoomPhysicalSize(leftCaption, main).Width + MainZoomPhysicalSize(rightCaption, main).Width;
                            var baseToolbarHeight = PhysicalToolbar();
                            var baseMainSize = main.Bounds.Size;
                            var basePaneSize = MainZoomPhysicalSize(pane, main);
                            var baseDpi = main.RenderScaling;
                            var baseCols = terminal.ScreenBuffer.GetSnapshot(0).Columns;
                            var baseFont = canvas!.TerminalFontSize;
                            Require(baseWidth > 10 && baseSidebar > 200 && baseCaptionWidth > 50 && baseToolbarHeight > 40 &&
                                baseMainSize.Width > 1000 && basePaneSize.Width > 1000 && baseCols is > 20 and < 220 && Original(),
                                "actual physical geometry and inert terminal dimensions before zoom");

                            var settingsButton = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                                button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.ToggleSettingsCommand));
                            var mainActivated = 0;
                            var mainDeactivated = 0;
                            var popupActivated = 0;
                            var popupDeactivated = 0;
                            main.Activated += (_, _) => mainActivated++;
                            main.Deactivated += (_, _) => mainDeactivated++;
                            MainZoomPress(settingsButton, main);
                            SettingsWindow? popup = null;
                            WaitFor(() => vm.IsSettingsOpen && (popup = main.OwnedWindows.OfType<SettingsWindow>()
                                .SingleOrDefault(item => item.IsVisible)) is not null,
                                "actual physical Settings action opens independent owned native window");
                            var settingsWindow = popup!;
                            var search = settingsWindow.FindControl<TextBox>("SettingsSearch")!;
                            settingsWindow.Activated += (_, _) => popupActivated++;
                            settingsWindow.Deactivated += (_, _) => popupDeactivated++;
                            LogSettingsActivation("owned Settings shown");
                            // This is the real native Window activation route,
                            // not a simulated IsActive assignment or callback.
                            settingsWindow.Activate();
                            Pump(100);
                            LogSettingsActivation("after public Settings Activate");
                            MainZoomPhysicalEditorFocus(search, settingsWindow, "physical native Settings search focus");
                            LogSettingsActivation("after real Settings search pointer");
                            // The two genuine strict diagnostic runs showed
                            // Headless's nonmodal activation reports BOTH windows
                            // IsActive, with no main Deactivated event, even after
                            // actual popup.Activate and routed physical search.
                            // Do not claim OS-exclusive window activation. Prove
                            // the actual focused editor belongs to the separate
                            // popup, with no focused element in the main tree.
                            bool SettingsOwnsActualFocus() =>
                                settingsWindow.IsActive && settingsWindow.IsVisible && main.IsVisible &&
                                search.IsFocused && !editor.IsFocused && search.IsEffectivelyVisible &&
                                search.IsEffectivelyEnabled && search.IsAttachedToVisualTree() &&
                                ReferenceEquals(settingsWindow.FocusManager?.GetFocusedElement(), search) &&
                                main.FocusManager?.GetFocusedElement() is Visual routedFocus &&
                                ReferenceEquals(routedFocus, search) &&
                                ReferenceEquals(TopLevel.GetTopLevel(routedFocus), settingsWindow) &&
                                !ReferenceEquals(main.FocusManager, settingsWindow.FocusManager) &&
                                ReferenceEquals(TopLevel.GetTopLevel(search), settingsWindow) &&
                                ReferenceEquals(settingsWindow.Owner, main) &&
                                main.OwnedWindows.Any(item => ReferenceEquals(item, settingsWindow)) &&
                                ReferenceEquals(desktop.MainWindow, main);
                            WaitFor(SettingsOwnsActualFocus,
                                "actual independent Settings search owns exact native focus and no focus belongs to main tree");
                            LogSettingsActivation("bounded Headless focus proof (not OS-exclusive activation)");
                            void LogSettingsActivation(string phase)
                            {
                                var mainFocus = main.FocusManager?.GetFocusedElement();
                                var popupFocus = settingsWindow.FocusManager?.GetFocusedElement();
                                static string FocusName(object? value) => value is Control control
                                    ? $"{control.GetType().Name}({control.Name})" : value?.GetType().Name ?? "<none>";
                                Console.WriteLine($"native main zoom Settings activation diagnostic: phase={phase}, " +
                                    $"main active={main.IsActive} visible={main.IsVisible} focus={FocusName(mainFocus)} mainEvents={mainActivated}/{mainDeactivated}, " +
                                    $"popup active={settingsWindow.IsActive} visible={settingsWindow.IsVisible} focus={FocusName(popupFocus)} popupEvents={popupActivated}/{popupDeactivated}, " +
                                    $"search focused={search.IsFocused} exactPopupFocus={ReferenceEquals(popupFocus, search)} exactMainFocus={ReferenceEquals(mainFocus, editor)} " +
                                    $"sharedFocusManager={ReferenceEquals(main.FocusManager, settingsWindow.FocusManager)}, " +
                                    $"sameOwner={ReferenceEquals(settingsWindow.Owner, main)} owned={main.OwnedWindows.Any(item => ReferenceEquals(item, settingsWindow))} " +
                                    $"sameLifetimeMain={ReferenceEquals(desktop.MainWindow, main)}, lifetimeWindows={string.Join(",", desktop.Windows.Select(item => $"{item.GetType().Name}:{item.IsActive}:{item.IsVisible}"))} " +
                                    $"searchTopLevel={ReferenceEquals(TopLevel.GetTopLevel(search), settingsWindow)}");
                            }
                            var popupSize = popup.Bounds.Size;
                            var popupDpi = popup.RenderScaling;
                            var popupSearchSize = MainZoomPhysicalSize(search, popup);
                            var popupFont = search.FontSize;
                            Require(popupSearchSize.Width > 100 && popupSearchSize.Height > 20 && Original(),
                                "actual independent popup has stable physical editor geometry");
                            Console.WriteLine("native main zoom preflight: real App pane and inert terminal, separate physically opened Settings search owns actual Headless focus (not OS-exclusive activation)");

                            var menus = NativeMenu.GetMenu(Application.Current!)?.Items.OfType<NativeMenuItem>().ToArray() ?? [];
                            var zoomMenu = menus.SingleOrDefault(item => item.Header is "界面缩放" or "Interface Zoom")?.Menu;
                            if (zoomMenu is null && Original() && SettingsOwnsActualFocus())
                                Console.WriteLine("native main zoom old outcome: actual owned Settings search focus but no app-owned main zoom action (Headless nonmodal activation not exclusive)");
                            Require(zoomMenu is not null, "native main zoom red: actual app-owned main zoom actions must be present");
                            // The actual physical Settings click/focus transfer
                            // may collapse a formerly nonempty composer selection.
                            // Measure its real settled state BEFORE the first zoom;
                            // every menu step must preserve this exact state, not
                            // retroactively attribute Settings focus changes to zoom.
                            Require(SettingsOwnsActualFocus() && Original(), "actual post-Settings selection baseline owns unchanged draft");
                            var popupSelectionStart = editor.SelectionStart;
                            var popupSelectionEnd = editor.SelectionEnd;
                            Console.WriteLine($"native main zoom actual selection: before Settings={selectionStart},{selectionEnd}; " +
                                $"after physical Settings focus, before any zoom={popupSelectionStart},{popupSelectionEnd}");
                            var outItem = MenuItem("缩小界面", "Zoom Out");
                            var inItem = MenuItem("放大界面", "Zoom In");
                            var reset = MenuItem("实际大小", "Actual Size");
                            var levelProperty = typeof(MainWindow).GetProperty("WorkspaceZoomLevel", hidden)!;
                            Require(levelProperty is not null && levelProperty.GetValue(main) is double l && l == 0,
                                "actual main starts at native level zero");
                            foreach (var (item, level) in new[] { (outItem, -.5), (outItem, -1d), (inItem, -.5), (reset, 0d) })
                            {
                                // Actual app-menu command (not simulated native
                                // OS accelerator or a private MainWindow call).
                                Require(item.Command is { } command && command.CanExecute(null),
                                    "actual mounted application menu command is available");
                                item.Command!.Execute(null);
                                var factor = Math.Pow(1.2, level);
                                WaitFor(() => Level() == level && MainZoomNear(MainZoomPhysicalSize(toggle, main).Width, baseWidth * factor, .8) &&
                                    MainZoomNear(MainZoomPhysicalSize(sidebar, main).Width, baseSidebar * factor, 1.2) &&
                                    MainZoomNear(MainZoomPhysicalSize(pane, main).Width, basePaneSize.Width, 1.5),
                                    "actual main layout and measured physical geometry at exact requested half-step");
                                var invariants = main.Bounds.Size == baseMainSize && main.RenderScaling == baseDpi &&
                                    MainZoomNear(PhysicalToolbar(), baseToolbarHeight, .8) &&
                                    MainZoomNear(MainZoomPhysicalSize(leftCaption, main).Width + MainZoomPhysicalSize(rightCaption, main).Width, baseCaptionWidth, .8) &&
                                    SettingsOwnsActualFocus() && popup.Bounds.Size == popupSize &&
                                    popup.RenderScaling == popupDpi && MainZoomNearSize(MainZoomPhysicalSize(search, popup), popupSearchSize) &&
                                    search.FontSize == popupFont && editor.SelectionStart == popupSelectionStart && editor.SelectionEnd == popupSelectionEnd &&
                                    ReferenceEquals(canvas.Session, terminal) && canvas.TerminalFontSize == baseFont && Inert() &&
                                    ContainsTerminalWitness() && Original();
                                if (!invariants)
                                {
                                    var toolbar = PhysicalToolbar();
                                    var captions = MainZoomPhysicalSize(leftCaption, main).Width + MainZoomPhysicalSize(rightCaption, main).Width;
                                    var searchSize = MainZoomPhysicalSize(search, popup);
                                    Console.WriteLine($"native main zoom invariant diagnostic: level={Level()} requested={level} " +
                                        $"mainSize={main.Bounds.Size}/{baseMainSize} ok={main.Bounds.Size == baseMainSize} " +
                                        $"mainDpi={main.RenderScaling}/{baseDpi} ok={main.RenderScaling == baseDpi} " +
                                        $"toolbar={toolbar}/{baseToolbarHeight} ok={MainZoomNear(toolbar, baseToolbarHeight, .8)} " +
                                        $"caption={captions}/{baseCaptionWidth} ok={MainZoomNear(captions, baseCaptionWidth, .8)} " +
                                        $"captionLogical={leftCaption.Width}+{rightCaption.Width} rowLogical={pane.RowDefinitions[0].Height.Value} " +
                                        $"mainToggle={MainZoomPhysicalSize(toggle, main).Width}/{baseWidth * factor} " +
                                        $"sidebar={MainZoomPhysicalSize(sidebar, main).Width}/{baseSidebar * factor} " +
                                        $"pane={MainZoomPhysicalSize(pane, main).Width}/{basePaneSize.Width}");
                                    LogSettingsActivation("zoom invariant failure");
                                    Console.WriteLine($"native main zoom popup diagnostic: owns={SettingsOwnsActualFocus()} " +
                                        $"mainEditorFocused={editor.IsFocused} searchAttached={search.IsAttachedToVisualTree()} " +
                                        $"searchVisible={search.IsEffectivelyVisible} searchEnabled={search.IsEffectivelyEnabled} " +
                                        $"mainFocusIsSearch={ReferenceEquals(main.FocusManager?.GetFocusedElement(), search)} " +
                                        $"mainFocusTopLevelIsPopup={main.FocusManager?.GetFocusedElement() is Visual routed && ReferenceEquals(TopLevel.GetTopLevel(routed), popup)} " +
                                        $"popupSize={popup.Bounds.Size}/{popupSize} ok={popup.Bounds.Size == popupSize} " +
                                        $"popupDpi={popup.RenderScaling}/{popupDpi} ok={popup.RenderScaling == popupDpi} " +
                                        $"searchSize={searchSize}/{popupSearchSize} ok={MainZoomNearSize(searchSize, popupSearchSize)} " +
                                        $"searchFont={search.FontSize}/{popupFont} ok={search.FontSize == popupFont} " +
                                        $"selection={editor.SelectionStart},{editor.SelectionEnd}/{popupSelectionStart},{popupSelectionEnd} " +
                                        $"selectionOk={editor.SelectionStart == popupSelectionStart && editor.SelectionEnd == popupSelectionEnd}");
                                    Console.WriteLine($"native main zoom terminal diagnostic: exactCanvasSession={ReferenceEquals(canvas.Session, terminal)} " +
                                        $"font={canvas.TerminalFontSize}/{baseFont} fontOk={canvas.TerminalFontSize == baseFont} " +
                                        $"columns={terminal.ScreenBuffer.GetSnapshot(0).Columns}/{baseCols} " +
                                        $"inert={Inert()} exactActiveTerminal={ReferenceEquals(vm.ActiveTerminal, terminal)} " +
                                        $"noWorkingDirectory={terminal.WorkingDirectory is null} " +
                                        $"noSession={typeof(TerminalTab).GetField("_session", hidden)!.GetValue(terminal) is null} " +
                                        $"noPtySession={typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(terminal) is null} " +
                                        $"witness={ContainsTerminalWitness()} original={Original()}");
                                    Console.WriteLine($"native main zoom durable diagnostic: owner={vm.ActiveThread?.ThreadId == targetId} " +
                                        $"vmDraft={vm.ComposerText == draft} editorDraft={editor.Text == draft} " +
                                        $"targetPersisted={observer.ReadComposerDraft(targetId) == draft} peerPersisted={observer.ReadComposerDraft(peerId) == peerDraft} " +
                                        $"targetTurns={observer.GetThread(targetId)?.Turns.Count} peerTurns={observer.GetThread(peerId)?.Turns.Count} " +
                                        $"queue={observer.ReadComposerQueue().Count} sourceUnchanged={File.ReadAllText(file) == "Retain source\n"}");
                                }
                                Require(invariants,
                                    "main-only zoom keeps native chrome, independent focused popup, terminal owner/font and exact draft selection");
                                if (level == -1)
                                    Require(terminal.ScreenBuffer.GetSnapshot(0).Columns > baseCols,
                                        "actual inert terminal reflows to more logical columns under smaller workspace UI");
                                Console.WriteLine($"native main zoom actual menu: level={level.ToString(System.Globalization.CultureInfo.InvariantCulture)} independent popup unchanged");
                            }
                            WaitFor(() => terminal.ScreenBuffer.GetSnapshot(0).Columns == baseCols,
                                "actual terminal viewport restores its original column count at reset");
                            popup.Close();
                            WaitFor(() => !vm.IsSettingsOpen && main.IsActive && Original(),
                                "actual Settings close returns to active main and exact retained draft");
                            // Prove a NEW nonempty keyboard selection in the same
                            // actual composer after the physical Settings visit.
                            // This must be preserved through the main keyboard
                            // zoom/resize/reset, independently of popup focus.
                            MainZoomPhysicalEditorFocus(editor, main, "physical main composer focus after Settings");
                            MainZoomChord(main, Key.A, PhysicalKey.A, "a");
                            Require(editor.IsFocused && ReferenceEquals(main.FocusManager?.GetFocusedElement(), editor) &&
                                editor.SelectedText == draft && (editor.SelectionStart == 0 && editor.SelectionEnd == draft.Length ||
                                editor.SelectionEnd == 0 && editor.SelectionStart == draft.Length) && Original(),
                                "actual original editor physically focused and exact nonempty selection before physical zoom");
                            selectionStart = editor.SelectionStart;
                            selectionEnd = editor.SelectionEnd;
                            Console.WriteLine($"native main zoom actual selection: after Settings close and physical reselect={selectionStart},{selectionEnd}");
                            MainZoomChord(main, Key.OemMinus, PhysicalKey.Minus, "-");
                            var smaller = Math.Pow(1.2, -.5);
                            WaitFor(() => Level() == -.5 && MainZoomNear(MainZoomPhysicalSize(sidebar, main).Width, baseSidebar * smaller, 1.2),
                                "actual physical primary-minus changes the current main, not draft content");
                            Require(editor.IsFocused && editor.SelectionStart == selectionStart && editor.SelectionEnd == selectionEnd && Original(),
                                "native keyboard zoom preserves editor focus and selected draft");

                            var logicalStart = pane.ColumnDefinitions[0].Width.Value;
                            var physicalStart = MainZoomPhysicalSize(sidebar, main).Width;
                            var start = MainZoomCenter(handle, main);
                            Require(main.InputHitTest(start) is Visual hit && (ReferenceEquals(hit, handle) || handle.IsVisualAncestorOf(hit)),
                                "actual transformed resize handle owns its physical pointer");
                            main.MouseMove(start); main.MouseDown(start, MouseButton.Left);
                            var end = start + new Point(48 * smaller, 0);
                            main.MouseMove(end, RawInputModifiers.LeftMouseButton); main.MouseUp(end, MouseButton.Left);
                            WaitFor(() => MainZoomNear(pane.ColumnDefinitions[0].Width.Value, logicalStart + 48, 1.5) &&
                                MainZoomNear(MainZoomPhysicalSize(sidebar, main).Width, physicalStart + 48 * smaller, 1.8),
                                "physical translated pane drag changes the stored width in logical workspace units");
                            Require(Original() && ContainsTerminalWitness() && Inert(), "physical zoomed pane resize leaves source, terminal owner and drafts intact");
                            // A real resize gesture may transfer focus. Keep
                            // its geometry/draft/terminal assertions above, then
                            // establish a fresh physical keyboard reset baseline
                            // rather than attributing any resize focus change to zoom.
                            Console.WriteLine($"native main zoom actual selection: immediately after pane resize={editor.SelectionStart},{editor.SelectionEnd}");
                            MainZoomPhysicalEditorFocus(editor, main, "physical main composer focus after pane resize");
                            MainZoomChord(main, Key.A, PhysicalKey.A, "a");
                            Require(editor.IsFocused && ReferenceEquals(main.FocusManager?.GetFocusedElement(), editor) &&
                                editor.SelectedText == draft && (editor.SelectionStart == 0 && editor.SelectionEnd == draft.Length ||
                                editor.SelectionEnd == 0 && editor.SelectionStart == draft.Length) && Original(),
                                "actual nonempty composer selection physically re-established before reset");
                            selectionStart = editor.SelectionStart;
                            selectionEnd = editor.SelectionEnd;
                            Console.WriteLine($"native main zoom actual selection: physical reselect before reset={selectionStart},{selectionEnd}");
                            MainZoomChord(main, Key.D0, PhysicalKey.Digit0, "0");
                            WaitFor(() => Level() == 0 && MainZoomNear(MainZoomPhysicalSize(sidebar, main).Width, logicalStart + 48, 1.5) &&
                                MainZoomNear(MainZoomPhysicalSize(toggle, main).Width, baseWidth, .8),
                                "physical primary-zero restores actual scale and durable logical width preference");
                            Require(main.Bounds.Size == baseMainSize && main.RenderScaling == baseDpi &&
                                MainZoomNear(PhysicalToolbar(), baseToolbarHeight, .8) && editor.IsFocused &&
                                editor.SelectionStart == selectionStart && editor.SelectionEnd == selectionEnd && Original() &&
                                ReferenceEquals(vm.ActiveTerminal, terminal) && ReferenceEquals(canvas.Session, terminal) && Inert() &&
                                ContainsTerminalWitness(), "reset keeps exact native owners and ordinary UI geometry");
                            Console.WriteLine("native main zoom accepted: actual App menu half-steps with owned Settings search focus unchanged, measured main-only geometry, physical pane resize and keyboard reset, inert terminal and drafts retained (Headless focus, not OS-exclusive activation)");
                            desktop.Shutdown(0);

                            NativeMenuItem MenuItem(string zh, string en) => zoomMenu!.Items.OfType<NativeMenuItem>()
                                .Single(item => item.Header == zh || item.Header == en);
                            double Level() => (double)levelProperty!.GetValue(main)!;
                            double PhysicalToolbar() => pane.TranslatePoint(new Point(0, pane.RowDefinitions[0].Height.Value), main)!.Value.Y -
                                pane.TranslatePoint(default, main)!.Value.Y;
                            bool Original() => vm.ActiveThread?.ThreadId == targetId && vm.ComposerText == draft && editor.Text == draft &&
                                observer.ReadComposerDraft(targetId) == draft && observer.ReadComposerDraft(peerId) == peerDraft &&
                                observer.GetThread(targetId)?.Turns.Count == 0 && observer.GetThread(peerId)?.Turns.Count == 0 &&
                                observer.ReadComposerQueue().Count == 0 && File.ReadAllText(file) == "Retain source\n";
                            bool Inert() => ReferenceEquals(vm.ActiveTerminal, terminal) && terminal.WorkingDirectory is null &&
                                typeof(TerminalTab).GetField("_session", hidden)!.GetValue(terminal) is null &&
                                typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(terminal) is null;
                            bool ContainsTerminalWitness() => terminal.ScreenBuffer.GetSnapshot(0).Lines.Any(row =>
                                new string(row.Select(cell => cell.Char).ToArray()).Contains("Zoom viewport witness", StringComparison.Ordinal));
                        }
                        catch (Exception error)
                        {
                            failure = ExceptionDispatchInfo.Capture(error);
                            desktop.Shutdown(1);
                        }
                    });
                });
            failure?.Throw();
            Require(exitCode == 0, "actual dedicated native App completed");
            return 0;
        }
        finally
        {
            foreach (var (key, value) in saved) Environment.SetEnvironmentVariable(key, value);
        }
    }

    private static bool MainZoomNear(double actual, double expected, double tolerance) => Math.Abs(actual - expected) <= tolerance;
    private static bool MainZoomNearSize(Size actual, Size expected) => MainZoomNear(actual.Width, expected.Width, .5) && MainZoomNear(actual.Height, expected.Height, .5);
    private static Point MainZoomCenter(Control control, Window window) => control.TranslatePoint(
        new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
    private static Size MainZoomPhysicalSize(Control control, Window window)
    {
        var start = control.TranslatePoint(default, window)!.Value;
        var end = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), window)!.Value;
        return new Size(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y));
    }
    // The drawer/selection transitions may still be changing the rendered
    // headless input scene. Do not infer focus from the first stale centre hit.
    // Settle a neutral pointer, then use an actual text presenter hit and
    // observe the physical event routed through the exact mounted editor.
    private static void MainZoomPhysicalEditorFocus(TextBox editor, Window window, string reason)
    {
        editor.BringIntoView();
        foreach (var neutral in new[] { new Point(3, 3), new Point(10, 10),
            new Point(window.Bounds.Width - 3, 3), new Point(3, window.Bounds.Height - 3) })
        {
            if (neutral.X <= 0 || neutral.Y <= 0 || neutral.X >= window.Bounds.Width || neutral.Y >= window.Bounds.Height) continue;
            if (window.InputHitTest(neutral) is Visual visual &&
                visual.GetVisualAncestors().Prepend(visual).Any(item => item is TextBox or Button ||
                    item is Control control && ToolTip.GetTip(control) is not null)) continue;
            window.MouseMove(neutral); break;
        }
        Pump(520);
        editor.BringIntoView();
        Point? target = null;
        TextPresenter? presenter = null;
        var down = 0;
        var up = 0;
        Point? priorPoint = null;
        TextPresenter? priorPresenter = null;
        var sourcePath = "";
        string Describe(Visual? visual) => visual is null ? "<none>" :
            string.Join(" > ", visual.GetVisualAncestors().Prepend(visual).Select(item =>
                item is Control control ? $"{item.GetType().Name}({control.Name})" : item.GetType().Name));
        bool Ready() => window.IsActive && window.IsVisible && editor.IsEffectivelyVisible &&
            editor.IsEffectivelyEnabled && editor.Focusable && !editor.IsReadOnly &&
            editor.IsMeasureValid && editor.IsArrangeValid && editor.IsAttachedToVisualTree() &&
            ReferenceEquals(TopLevel.GetTopLevel(editor), window);
        bool Owns(Point point) => Ready() && presenter is { IsEffectivelyVisible: true } &&
            editor.IsVisualAncestorOf(presenter) && presenter.IsMeasureValid && presenter.IsArrangeValid &&
            window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, editor) || editor.IsVisualAncestorOf(hit));
        EventHandler<PointerPressedEventArgs> pressed = (_, args) =>
        {
            if (args.Source is Visual visual && (ReferenceEquals(visual, editor) || editor.IsVisualAncestorOf(visual)))
            { down++; sourcePath = Describe(visual); }
        };
        EventHandler<PointerReleasedEventArgs> released = (_, args) =>
        {
            if (args.Source is Visual visual && (ReferenceEquals(visual, editor) || editor.IsVisualAncestorOf(visual))) up++;
        };
        editor.AddHandler(InputElement.PointerPressedEvent, pressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        editor.AddHandler(InputElement.PointerReleasedEvent, released, RoutingStrategies.Tunnel, handledEventsToo: true);
        try
        {
            WaitFor(() =>
            {
                if (!Ready()) return false;
                foreach (var candidate in editor.GetVisualDescendants().OfType<TextPresenter>().Where(item => item.IsEffectivelyVisible))
                {
                    if (candidate.Bounds.Width < 2 || candidate.Bounds.Height < 2) continue;
                    presenter = candidate;
                    foreach (var y in new[] { .25, .5, .75 })
                    foreach (var x in new[] { .05, .25, .5 })
                        if (candidate.TranslatePoint(new Point(candidate.Bounds.Width * x, candidate.Bounds.Height * y), window) is { } point &&
                            Owns(point))
                        {
                            var stable = ReferenceEquals(priorPresenter, candidate) && priorPoint is { } last &&
                                MainZoomNear(last.X, point.X, .1) && MainZoomNear(last.Y, point.Y, .1);
                            priorPoint = point; priorPresenter = candidate;
                            if (!stable) return false; // force another dispatcher/render pump
                            target = point; return true;
                        }
                }
                return false;
            }, reason + ": actual mounted text presenter owns pointer");
            window.MouseMove(target!.Value); Pump(90);
            Require(Owns(target.Value), reason + ": exact presenter still owns measured pointer after move");
            window.MouseDown(target.Value, MouseButton.Left);
            window.MouseUp(target.Value, MouseButton.Left);
            WaitFor(() => down > 0 && up > 0 && editor.IsFocused &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor),
                reason + ": real routed down/up and exact editor focus");
            Console.WriteLine($"native main zoom physical editor focus: reason={reason}, active={window.IsActive}, " +
                $"point={target}, hit={Describe(window.InputHitTest(target!.Value) as Visual)}, " +
                $"routeDown={down}, routeUp={up}, source={sourcePath}, focus={Describe(window.FocusManager?.GetFocusedElement() as Visual)}");
        }
        catch (InvalidOperationException)
        {
            Console.WriteLine($"native main zoom focus diagnostic: reason={reason}, active={window.IsActive}, " +
                $"editor={editor.Bounds}, visible={editor.IsEffectivelyVisible}, enabled={editor.IsEffectivelyEnabled}, " +
                $"focusable={editor.Focusable}, readOnly={editor.IsReadOnly}, focused={editor.IsFocused}, " +
                $"presenter={presenter?.Bounds}, point={target}, hit={Describe(target is { } p ? window.InputHitTest(p) as Visual : null)}, " +
                $"focus={Describe(window.FocusManager?.GetFocusedElement() as Visual)}, routeDown={down}, routeUp={up}, source={sourcePath}");
            throw;
        }
        finally
        {
            editor.RemoveHandler(InputElement.PointerPressedEvent, pressed);
            editor.RemoveHandler(InputElement.PointerReleasedEvent, released);
        }
    }
    private static void MainZoomPress(Control control, Window window)
    {
        Point point = default;
        WaitFor(() => control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Bounds is { Width: > 0, Height: > 0 } &&
            window.InputHitTest(point = MainZoomCenter(control, window)) is Visual hit &&
            (ReferenceEquals(control, hit) || control.IsVisualAncestorOf(hit)), "actual native pointer target");
        window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(100);
    }
    private static void MainZoomChord(Window window, Key key, PhysicalKey physical, string symbol)
    {
        window.KeyPress(key, RawInputModifiers.Control, physical, symbol);
        window.KeyRelease(key, RawInputModifiers.Control, physical, symbol);
        Pump(100);
    }
}
