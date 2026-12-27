using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorWidthPreference(bool keyboard = false)
    {
        var dir = Directory.CreateTempSubdirectory("libercode-inspector-width-");
        try
        {
            var path = Path.Combine(dir.FullName, "fixture.sqlite");
            using var db = new SqliteOrchestrationEngine(path);
            var thread = db.CreateThread("width-fixture", "Fixture", "Inspector width", Selection);
            const string key = "desktop.inspector-width";
            const string draft = "An untouched draft";
            db.WriteComposerDraft(thread.ThreadId, draft);
            double preferred;
            var owner = Open(db, 1600);
            try
            {
                var before = Track(owner);
                Require(before >= 500 && db.ReadSetting(key) is null, "the untouched wider window uses its responsive default");
                owner.Width = 900;
                Pump(220);
                Require(Track(owner) < before && db.ReadSetting(key) is null, "narrowing before the first drag never creates a saved width");
                owner.Width = 1600;
                Pump(220);
                Require(Math.Abs(Track(owner) - before) < 1, "the default inspector grows back with available space");

                var handle = owner.FindControl<Border>("InspectorResizeHandle")!;
                Require(handle.IsEffectivelyVisible, "the actual native inspector resize handle is mounted");
                if (keyboard)
                {
                    var vm = (MainWindowViewModel)owner.DataContext!;
                    Require(owner.IsActive && handle.IsEffectivelyEnabled && Math.Abs(Track(owner) - before) < 1 &&
                        db.ReadSetting(key) is null, "keyboard resize same genuine default-width fixture is ready");
                    Console.WriteLine("Native keyboard resize preflight: actual visible default pane, active window and unsaved preference.");
                    Require(handle.Focusable && handle.IsTabStop && handle.Focus(NavigationMethod.Tab) &&
                        handle.IsFocused && ReferenceEquals(owner.FocusManager?.GetFocusedElement(), handle),
                        "the native inspector separator must accept keyboard focus");
                    owner.MouseMove(new Point(1, 1));
                    Pump(200);
                    Require(handle.GetVisualDescendants().OfType<Border>().Any(line =>
                        line.Classes.Contains("resizeLine") && line.Opacity >= 0.99),
                        "the keyboard-focused separator visibly displays its accent without hover");

                    Press(Key.Left, PhysicalKey.ArrowLeft);
                    Width(before + 16, "plain Left grows the visible pane by 16 and saves it");
                    Press(Key.Right, PhysicalKey.ArrowRight);
                    Width(before, "plain Right shrinks the visible pane by 16 and saves it");
                    Press(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
                    Width(before + 16, "Shift remains allowed like the frozen separator");
                    Press(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Control);
                    Press(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Alt);
                    Press(Key.ImeProcessed, PhysicalKey.ArrowRight);
                    Width(before + 16, "modified and IME-processed keys do not resize");
                    Press(Key.Home, PhysicalKey.Home);
                    Width(360, "Home clamps to the existing readable minimum");
                    Press(Key.Right, PhysicalKey.ArrowRight);
                    Width(360, "Right cannot collapse the pane or replace the preference at minimum");
                    Press(Key.End, PhysicalKey.End);
                    var pane = owner.FindControl<Grid>("PaneGrid")!;
                    var zoom = (double)typeof(MainWindow).GetProperty("WorkspaceZoomFactor",
                        BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;
                    var width = owner.Bounds.Width / zoom;
                    var maximum = Math.Max(360, Math.Min(width * 0.7,
                        width - pane.ColumnDefinitions[0].Width.Value - 360));
                    Width(maximum, "End uses the exact existing layout maximum");
                    Press(Key.Left, PhysicalKey.ArrowLeft);
                    Width(maximum, "Left cannot exceed the existing maximum");

                    var editor = owner.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                    Require(editor.Focus() || editor.IsFocused, "actual composer can take focus away from the separator");
                    Press(Key.Home, PhysicalKey.Home);
                    Width(maximum, "a plain Home in the composer is not intercepted");

                    vm.IsRightPanelMaximized = true;
                    Pump(260);
                    Require(!handle.IsEffectivelyVisible && !handle.Focus(NavigationMethod.Tab),
                        "the maximized separator cannot be keyboard focused");
                    Press(Key.Home, PhysicalKey.Home);
                    Require(Saved() == maximum, "maximized pane does not replace preference");
                    vm.IsRightPanelMaximized = false;
                    Pump(260);
                    vm.IsRightPanelOpen = false;
                    Pump(260);
                    Require(!handle.IsEffectivelyVisible && !handle.Focus(NavigationMethod.Tab),
                        "the hidden separator cannot be keyboard focused");
                    Press(Key.End, PhysicalKey.End);
                    Require(Saved() == maximum, "hidden pane does not replace preference");
                    vm.IsRightPanelOpen = true;
                    Pump(260);
                    Require(handle.Focus(NavigationMethod.Tab) && handle.IsFocused, "reopened separator regains keyboard focus");
                    Press(Key.Home, PhysicalKey.Home);
                    Width(360, "reopened separator remains keyboard operable");
                    var dragStart = Center(handle, owner);
                    var dragEnd = new Point(dragStart.X - 100, dragStart.Y);
                    owner.MouseMove(dragStart);
                    owner.MouseDown(dragStart, MouseButton.Left);
                    owner.MouseMove(dragEnd, RawInputModifiers.LeftMouseButton);
                    Pump(100);
                    var preview = Track(owner);
                    Require(handle.IsFocused && preview >= 440 && Saved() == 360, "captured drag previews without writing");
                    Press(Key.End, PhysicalKey.End);
                    Require(Math.Abs(Track(owner) - preview) < 1 && Saved() == 360,
                        "keyboard input cannot replace a captured pointer drag");
                    owner.MouseUp(dragEnd, MouseButton.Left);
                    Pump(270);
                    preferred = Track(owner);
                    Width(preferred, "the real pointer release still persists its preview");
                    Console.WriteLine("Native keyboard separator exact focus, steps, clamp, hidden/maximized/IME/modified refusal and captured pointer regression.");

                    void Press(Key keyCode, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
                    {
                        owner.KeyPress(keyCode, modifiers, physical, null);
                        owner.KeyRelease(keyCode, modifiers, physical, null);
                        Pump(80);
                    }
                    double Saved() => double.TryParse(db.ReadSetting(key), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var value) ? value : double.NaN;
                    void Width(double expected, string description) => Require(Math.Abs(Track(owner) - expected) < 1 &&
                        Math.Abs(Saved() - expected) < 1 && vm.IsRightPanelOpen && !vm.IsRightPanelMaximized, description);
                }
                else
                {
                    var hit = Center(handle, owner);
                    var end = new Point(hit.X - 100, hit.Y);
                    owner.MouseMove(hit);
                    owner.MouseDown(hit, MouseButton.Left);
                    owner.MouseMove(end, RawInputModifiers.LeftMouseButton);
                    Pump(100);
                    preferred = Track(owner);
                    Require(preferred >= before + 80 && db.ReadSetting(key) is null,
                        "a real splitter drag grows the pane but does not save while still captured");
                    owner.MouseUp(end, MouseButton.Left);
                    Pump(270);
                    Require(double.TryParse(db.ReadSetting(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var saved) &&
                        Math.Abs(saved - preferred) < 1 && Math.Abs(Track(owner) - preferred) < 1,
                        "releasing the actual inspector splitter durably commits the user width");
                    owner.Width = 900;
                    Pump(230);
                    Require(Track(owner) < preferred && db.ReadSetting(key) == saved.ToString("R", CultureInfo.InvariantCulture),
                        "narrowing temporarily clamps presentation without overwriting the chosen width");
                }
            }
            finally { Close(owner); }
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var newWindow = Open(reopened, 1500);
            try
            {
                Require(Math.Abs(Track(newWindow) - preferred) < 1,
                    "a new native window with a new workspace and SQLite reader restores the override");
                Require(reopened.ReadComposerDraft(thread.ThreadId) == draft &&
                    reopened.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                    reopened.ReadComposerQueue().Count == 0, "presentation changes do not touch or send the draft");
            }
            finally { Close(newWindow); }
            Console.WriteLine(keyboard
                ? "Native inspector keyboard width persists across a fresh workspace and leaves draft/queue untouched."
                : "Native inspector width follows responsive bounds and persists an explicit drag on release.");

            MainWindow Open(SqliteOrchestrationEngine store, double width)
            {
                var vm = new MainWindowViewModel(store)
                {
                    ActiveThread = store.GetThread(thread.ThreadId),
                    IsRightPanelOpen = true
                };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm.Settings, null);
                var window = new MainWindow { Width = width, Height = 750, DataContext = vm };
                window.Show();
                Pump(250);
                return window;
            }

            static double Track(MainWindow window) => window.FindControl<Grid>("PaneGrid")!.ColumnDefinitions[2].Width.Value;

            static void Close(MainWindow window)
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window.DataContext, null);
            }
        }
        finally { dir.Delete(recursive: true); }
    }
}
