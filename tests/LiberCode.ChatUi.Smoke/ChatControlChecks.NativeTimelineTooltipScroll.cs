using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Diagnostics;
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
    internal static void NativeTimelineTooltipScroll()
    {
        Run(keyboard: false);
        Run(keyboard: true);
        Console.WriteLine("Native timeline tooltip accepted: one-pixel movement dismisses mouse origin and preserves actual Tab-tooltip origin.");

        static void Run(bool keyboard)
        {
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("rail-tooltip-scroll", "Fixture", "Owned timeline", Selection);
            for (var i = 0; i < 34; ++i)
                engine.AppendTurn(thread.ThreadId, $"Native inert request {i:D2}",
                    $"Native inert answer {i:D2}.\n\nA second line makes the real viewport scroll.", Selection);
            var workspace = new MainWindowViewModel(engine, staticPreview: true)
            {
                ActiveThread = engine.GetThread(thread.ThreadId)
            };
            var timeline = new MessagesTimeline { DataContext = workspace };
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var rail = timeline.FindControl<TimelineMinimapRail>("Minimap")!;
            var previous = timeline.FindControl<Button>("MinimapPrevious")!;
            var window = new Window { Content = timeline, Width = 760, Height = 480 };
            try
            {
                window.Show();
                window.Activate();
                WaitFor(() => window.IsActive && rail.IsEffectivelyVisible && rail.Bounds.Height > 30 &&
                    scroll.IsEffectivelyVisible && scroll.ScrollBarMaximum.Y > 1000,
                    "the real native history, rail and scrollable viewport are loaded");
                scroll.Offset = new Vector(scroll.Offset.X, scroll.ScrollBarMaximum.Y / 2);
                WaitFor(() => scroll.Offset.Y > 100 && scroll.ScrollBarMaximum.Y - scroll.Offset.Y > 100 &&
                    previous.IsEffectivelyVisible && previous.IsEffectivelyEnabled,
                    "the timeline is away from both edges with a real preceding keyboard focus stop");
                Pump(100);
                var at = Center(rail, window);
                var off = scroll.TranslatePoint(new Point(scroll.Bounds.Width / 2, scroll.Bounds.Height * .7), window)
                    ?? throw new InvalidOperationException("The measured viewport has no outside pointer target.");
                Require(OwnsHit() && window.InputHitTest(off) is Visual away &&
                    !ReferenceEquals(away, rail) && !rail.IsVisualAncestorOf(away),
                    "the rail and the genuine nonrail pointer location are independent");

                var origins = new List<NavigationMethod>();
                rail.GotFocus += (_, args) => origins.Add(args.NavigationMethod);
                if (keyboard)
                {
                    window.MouseMove(off);
                    Require(previous.Focus() || previous.IsFocused, "the actual previous-turn button takes focus before Tab");
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    WaitFor(() => rail.IsFocused && origins.Count == 1 && origins[0] == NavigationMethod.Tab &&
                        ToolTip.GetIsOpen(rail),
                        "a real Tab key traverses from the ordinary preceding control, and opens its actual rail ToolTip");
                }
                else
                {
                    window.MouseMove(at);
                    window.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
                    // Keep the native pointer modality exact even on a host
                    // whose plain focusable Control needs explicit focus.
                    if (!rail.IsFocused) rail.Focus(NavigationMethod.Pointer);
                    window.MouseMove(off, RawInputModifiers.LeftMouseButton);
                    window.MouseUp(off, MouseButton.Left, RawInputModifiers.None);
                    WaitFor(() => rail.IsFocused && origins.Contains(NavigationMethod.Pointer) && !rail.IsPointerOver &&
                        !ToolTip.GetIsOpen(rail), "real native pointer-press focus remains after leaving the rail without a turn jump");
                }

                window.MouseMove(at);
                WaitFor(() => OwnsHit() && rail.IsFocused && rail.IsPointerOver &&
                    rail.PreviewTurn is { MinimapPrompt.Length: > 0 },
                    "the real hovered rail retains its focus and has an owned preview target");
                // Plain render pumping does not execute toolkit tooltip timers.
                if (!ToolTip.GetIsOpen(rail)) RunTimerLoop();
                WaitFor(() => ToolTip.GetIsOpen(rail) &&
                    rail.GetValue(ToolTipDiagnostics.ToolTipProperty) is ToolTip { IsEffectivelyVisible: true },
                    "the real hovered native Tooltip materializes through the dispatcher timer");
                var before = scroll.Offset;
                var expected = before.Y + 1;
                Require(expected < scroll.ScrollBarMaximum.Y &&
                    origins[^1] == (keyboard ? NavigationMethod.Tab : NavigationMethod.Pointer),
                    "one-pixel movement is available and the current native focus modality was observed");
                if (!keyboard)
                    Console.WriteLine("Native timeline tooltip preflight: mouse-origin focus and real hovered rail tooltip survive setup before one-pixel movement.");

                var moved = false;
                scroll.ScrollChanged += (_, args) =>
                {
                    if (ReferenceEquals(args.Source, scroll) && Math.Abs(args.OffsetDelta.Y - 1) < .01)
                        moved = true;
                };
                scroll.Offset = new Vector(before.X, expected);
                WaitFor(() => moved && Math.Abs(scroll.Offset.Y - expected) < .01, "the actual MessageScroll raised a precise one-pixel viewport change");
                Pump(220);
                Require(Math.Abs(scroll.Offset.Y - expected) < .01 && rail.IsFocused && rail.IsPointerOver &&
                    OwnsHit() && workspace.ActiveThread?.ThreadId == thread.ThreadId && engine.GetThread(thread.ThreadId)!.Turns.Count == 34,
                    "the identical trigger remains under the stationary pointer, with the same focus and saved conversation");
                if (keyboard)
                    Require(ToolTip.GetIsOpen(rail), "the real Tab-origin hover tooltip stays open across the same native movement");
                else
                    Require(!ToolTip.GetIsOpen(rail),
                        "W1200 red: real viewport scrolling must close the mouse-origin rail tooltip without moving pointer or focus");

                bool OwnsHit() => window.InputHitTest(at) is Visual hit &&
                    (ReferenceEquals(hit, rail) || rail.IsVisualAncestorOf(hit));
            }
            finally { window.Close(); }
        }
    }
}
