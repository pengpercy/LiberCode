using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen Sidebar.browser.test.tsx:232: the terminal-open/focus transition
    // is backed by an already-existing display-only native terminal, no PTY.
    internal static void NativeSidebarQuickModifier()
    {
        var store = new InMemoryOrchestrationEngine();
        var threads = Enumerable.Range(0, 6).Select(index =>
            store.CreateThread("quick-primary-hints", "Fixture", "Thread " + index, Selection)).ToArray();
        using var terminal = new TerminalTab("quick-primary-hint-inert", "Display only", "Inert terminal");
        var vm = new MainWindowViewModel(store, staticPreview: true) { ActiveThread = threads[0], ActiveTerminal = terminal };
        vm.Terminals.Add(terminal);
        var window = new MainWindow { Width = 1250, Height = 800, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(170);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var input = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            var terminalPane = window.FindControl<Border>("TerminalPane")!;
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var search = sidebar.FindControl<TextBox>("ThreadSearchField")!;
            var mac = OperatingSystem.IsMacOS();
            var modifier = mac ? RawInputModifiers.Meta : RawInputModifiers.Control;
            var key = mac ? Key.LWin : Key.LeftCtrl;
            var prefix = mac ? "⌘" : "Ctrl+";
            Button[] Rows() => sidebar.GetVisualDescendants().OfType<Button>()
                .Where(row => row.IsEffectivelyVisible && row.Classes.Contains("threadRow") &&
                    row.DataContext is ThreadRow thread && threads.Any(item => item.ThreadId == thread.Thread.ThreadId)).ToArray();
            Border Badge(Button row) => row.GetVisualDescendants().OfType<Border>()
                .Single(border => border.Classes.Contains("sidebarShortcutBadge"));
            var rows = Rows();
            Require(window.IsActive && sidebar.IsEffectivelyVisible && rows.Length == threads.Length &&
                vm.ActiveThread?.ThreadId == threads[0].ThreadId && !vm.IsTerminalOpen &&
                input.IsEffectivelyVisible && input.Focus() && input.IsFocused, "exact six mounted ordinary rows and independent composer focus");
            var badges = rows.Select(Badge).ToArray();
            var contexts = rows.Select(row => row.DataContext).ToArray();
            var changes = 0;
            foreach (var badge in badges)
            {
                badge.PropertyChanged += (_, change) => { if (change.Property == Visual.IsVisibleProperty) changes++; };
                ((TextBlock)badge.Child!).PropertyChanged += (_, change) =>
                { if (change.Property == TextBlock.TextProperty) changes++; };
            }
            bool SameRows() => Rows().SequenceEqual(rows) &&
                rows.Select(row => row.DataContext).SequenceEqual(contexts, ReferenceEqualityComparer.Instance) &&
                rows.Select(Badge).SequenceEqual(badges);
            bool Hidden() => badges.All(badge => !badge.IsVisible);
            bool Unchanged() => vm.ActiveThread?.ThreadId == threads[0].ThreadId &&
                vm.Terminals.Count == 1 && ReferenceEquals(vm.ActiveTerminal, terminal) &&
                threads.All(thread => store.GetThread(thread.ThreadId)?.Turns.Count == 0);
            Require(Hidden() && SameRows() && Unchanged() && changes == 0,
                "all native badges hidden, exact row/context identities and untouched conversations");
            Console.WriteLine("Native sidebar quick modifier preflight: six mounted ordinary row identities, hidden hints and an inert drawer terminal.");

            var clock = Stopwatch.StartNew();
            long primaryAt = -1;
            long focusAt = -1;
            void ObservePrimary(object? sender, KeyEventArgs args)
            {
                if (args.Key == key && args.KeyModifiers == (mac ? KeyModifiers.Meta : KeyModifiers.Control) &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), input) && primaryAt < 0)
                    primaryAt = clock.ElapsedMilliseconds;
            }
            void ObserveTerminalFocus(object? sender, FocusChangedEventArgs args)
            {
                if (ReferenceEquals(args.NewFocusedElement, canvas) && focusAt < 0) focusAt = clock.ElapsedMilliseconds;
            }
            window.AddHandler(InputElement.KeyDownEvent, ObservePrimary, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            canvas.GotFocus += ObserveTerminalFocus;
            // The convenience HeadlessWindowExtensions pump UI jobs both
            // before and after raw input. This timing-sensitive first press
            // uses the same mounted Headless backend as accepted native
            // terminal/PR lifecycle fixtures, not a product handler or fake
            // state change. Normal RawInput routes the actual keyboard event.
            RawHeadlessInput("KeyPress", [typeof(Key), typeof(RawInputModifiers), typeof(PhysicalKey), typeof(string)],
                [key, modifier, PhysicalKey.None, null]);
            Require(primaryAt >= 0 && input.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), input),
                "actual raw Headless primary key routed through the mounted window and current composer");
            // Same actual native open/focus transition as the frozen browser
            // fixture: opening an existing display-only owner, not shell spawn.
            vm.IsTerminalOpen = true;
            var openAt = clock.ElapsedMilliseconds; // transition and synchronous native observers returned
            Console.WriteLine($"Native sidebar quick modifier opening: primary={primaryAt}ms open={openAt}ms pane={terminalPane.Bounds.Height} visible={canvas.IsEffectivelyVisible} enabled={canvas.IsEffectivelyEnabled} arranged={canvas.IsArrangeValid} focused={canvas.IsFocused}.");
            WaitFor(() => window.IsActive && terminalPane.Bounds.Height > 0 && terminalPane.IsArrangeValid &&
                drawer.IsEffectivelyVisible && canvas.IsAttachedToVisualTree() && canvas.IsEffectivelyVisible &&
                canvas.IsEffectivelyEnabled && canvas.Focusable && canvas.IsArrangeValid &&
                canvas.Bounds.Width > 0 && canvas.Bounds.Height > 0 && ReferenceEquals(canvas.Session, terminal) &&
                ReferenceEquals(TopLevel.GetTopLevel(canvas), window),
                "opening the already-owned inert drawer mounts its exact arranged focusable terminal");
            Console.WriteLine($"Native sidebar quick modifier arranged: pane={terminalPane.Bounds.Height} canvas={canvas.Bounds.Width}x{canvas.Bounds.Height} focused={canvas.IsFocused}.");
            if (!canvas.IsFocused) canvas.Focus();
            WaitFor(() => canvas.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas),
                "native exact terminal takes actual keyboard focus while primary is held");
            window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            Require(Hidden() && SameRows() && Unchanged(), "quick terminal transition preserves the mounted sidebar and conversation");
            window.RemoveHandler(InputElement.KeyDownEvent, ObservePrimary);
            canvas.GotFocus -= ObserveTerminalFocus;
            Require(primaryAt >= 0 && focusAt >= 0 && focusAt >= primaryAt && openAt >= primaryAt,
                "actual native routed primary and terminal focus were observed");
            Console.WriteLine($"Native sidebar quick modifier timing: primary={primaryAt}ms open={openAt}ms focus={focusAt}ms release={clock.ElapsedMilliseconds}ms notifications={changes}.");
            Require(openAt - primaryAt < 200,
                "actual terminal opening completed within the 200ms primary hint dwell; invalid timing is not an alignment result");
            if (changes != 0)
                Console.WriteLine("Native sidebar quick modifier OLD red: quick primary terminal opening emitted badge visibility/text notifications.");
            Require(changes == 0, "quick primary terminal opening makes zero native badge visibility/text notifications");
            RunTimerLoop();
            Require(Hidden() && changes == 0 && canvas.IsFocused && SameRows() && Unchanged(),
                "retired delayed hold cannot show hints after terminal focus and primary release");
            Console.WriteLine("Native sidebar quick modifier accepted: actual terminal transition has zero hint notifications and no row replacement.");

            // Starting while terminal owns focus must not arm a hold.
            window.KeyPress(key, modifier, PhysicalKey.None, null);
            RunTimerLoop();
            Require(Hidden() && changes == 0 && canvas.IsFocused, "terminal-owned primary hold never shows sidebar hints");
            window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            Require(input.Focus() && input.IsFocused, "ordinary composer regains separate native focus");
            window.KeyPress(key, modifier, PhysicalKey.None, null);
            Require(Hidden() && changes == 0, "ordinary hold does not synchronously show jump hints");
            RunTimerLoop();
            Require(SameRows() && badges.All(badge => badge.IsVisible) &&
                badges.Select(badge => ((TextBlock)badge.Child!).Text).ToHashSet().SetEquals(
                    Enumerable.Range(1, rows.Length).Select(number => prefix + number)) && Unchanged(),
                "native timer dwell shows exactly the six numbered hints on the same rows");
            var heldChanges = changes;
            window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            Require(Hidden() && changes > heldChanges && SameRows() && Unchanged(),
                "actual primary release hides hints without navigation");
            Console.WriteLine("Native sidebar quick modifier long hold: native dispatcher dwell shows exact numbers, release hides without navigation.");

            var releasedChanges = changes;
            window.KeyPress(key, modifier, PhysicalKey.None, null);
            Require(search.Focus() && search.IsFocused, "search takes real focus before delayed hold ends");
            RunTimerLoop();
            Require(Hidden() && changes == releasedChanges && SameRows(), "search focus retires delayed hold without showing badges");
            window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            Require(input.Focus() && input.IsFocused, "ordinary composer receives native focus again");
            window.KeyPress(key, modifier, PhysicalKey.None, null);
            window.KeyPress(Key.LeftShift, modifier | RawInputModifiers.Shift, PhysicalKey.ShiftLeft, null);
            window.KeyRelease(Key.LeftShift, modifier, PhysicalKey.ShiftLeft, null);
            RunTimerLoop();
            Require(Hidden() && changes == releasedChanges && SameRows() && Unchanged(),
                "a second modifier chord retires the visual hint without rearming the same held primary");
            window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            Console.WriteLine("Native sidebar quick modifier retirement: terminal/search/chord guards keep stale timers silent.");

            void RawHeadlessInput(string name, Type[] parameters, object?[] arguments)
            {
                var platform = window.PlatformImpl ?? throw new InvalidOperationException("Missing mounted Headless platform.");
                var headless = platform.GetType().GetInterfaces().SingleOrDefault(type =>
                    type.FullName == "Avalonia.Headless.IHeadlessWindow")
                    ?? throw new InvalidOperationException("Missing exact mounted Headless input interface.");
                var method = headless.GetMethod(name, parameters)
                    ?? throw new InvalidOperationException($"Missing real Headless platform {name} input.");
                method.Invoke(platform, arguments);
            }
        }
        finally { window.Close(); }
    }
}
