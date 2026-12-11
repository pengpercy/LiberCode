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
    internal static void TerminalPendingFocus()
    {
        foreach (var interaction in new[] { "none", "focus", "keydown", "pointerdown" })
            Verify(interaction);

        static void Verify(string interaction)
        {
            var seed = new InMemoryOrchestrationEngine();
            var current = seed.CreateThread("fixture-project", "Fixture", "Pending terminal attention", Selection);
            var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine([current]), staticPreview: true)
            {
                ActiveThread = current,
                IsRightPanelOpen = true
            };
            using var target = new TerminalTab("pending", "Pending local display", "");
            using var notRequested = new TerminalTab("not-requested", "Independent local display", "");
            var window = new MainWindow { Width = 1100, Height = 725, DataContext = workspace };
            window.Show();
            try
            {
                Pump(170);
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                var terminal = inspector.FindControl<TerminalDrawer>("InspectorTerminalView")!;
                var surface = terminal.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                Require(editor.IsEffectivelyVisible && editor.Focus(), "the actual native Composer can take keyboard focus");
                editor.Text = "preserve my draft";
                editor.SelectAll();
                if (interaction == "focus")
                {
                    var outside = window.GetVisualDescendants().OfType<Button>().First(button =>
                        button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Focusable && !composer.IsVisualAncestorOf(button));
                    Require(outside.Focus() && !editor.IsFocused, "the focus-interaction case begins outside the Composer");
                }

                // The production right-panel observer has requested focus,
                // but the exact terminal attachment is not yet available.
                workspace.ActiveRightPanelTab = "Terminal";
                Require(surface.Session is null, "the real terminal surface still waits for its attachment");
                switch (interaction)
                {
                    case "focus":
                        Require(editor.Focus(), "a real Composer focus change happens before the terminal attachment");
                        break;
                    case "keydown":
                        window.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
                        window.KeyRelease(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
                        window.KeyTextInput("a");
                        break;
                    case "pointerdown":
                        var destination = editor.TranslatePoint(new Point(14, editor.Bounds.Height / 2), window)!.Value;
                        window.MouseDown(destination, MouseButton.Left);
                        window.MouseUp(destination, MouseButton.Left);
                        break;
                }
                var preservedText = editor.Text;
                var preservedCaret = editor.CaretIndex;
                var preservedStart = editor.SelectionStart;
                var preservedEnd = editor.SelectionEnd;

                // Mount the exact owner before the normal UI Loaded turn; a
                // second tab can exist but never receives the pending focus.
                workspace.Terminals.Add(notRequested);
                workspace.Terminals.Add(target);
                workspace.ActiveTerminal = target;
                Pump(180);
                Require(surface.IsEffectivelyVisible && ReferenceEquals(surface.Session, target),
                    "the expected inert terminal attachment actually arrives in the current inspector");
                if (interaction == "none")
                {
                    Require(surface.IsFocused && !editor.IsFocused,
                        "an unchanged pending request focuses the matching attached terminal once");
                    Require(editor.Focus(), "after consuming the one-shot request the Composer can take focus again");
                    Pump(120);
                    Require(editor.IsFocused && !surface.IsFocused, "no replay steals focus after the exact mount was observed");
                }
                else
                {
                    Require(editor.IsFocused && !surface.IsFocused,
                        $"Composer {interaction} cancels a real pending terminal focus request before attachment");
                    Require(editor.Text == preservedText && editor.CaretIndex == preservedCaret &&
                        editor.SelectionStart == preservedStart && editor.SelectionEnd == preservedEnd,
                        "a canceled pending request cannot rewrite Composer text, caret, or selection");
                }
            }
            finally { window.Close(); }
        }
    }
}
