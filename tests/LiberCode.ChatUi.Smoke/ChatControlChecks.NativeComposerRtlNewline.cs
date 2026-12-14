using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerRtlNewline()
    {
        // ComposerPromptEditorTiptap.input.browser.test.tsx:725. Observe the real caret, not the alignment property.
        const string arabic = "اكتب الدالة";
        var engine = new InMemoryOrchestrationEngine();
        var first = engine.CreateThread("rtl", "Fixture", "Arabic draft", Selection);
        var other = engine.CreateThread("rtl", "Fixture", "Other draft", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = first, ComposerText = arabic };
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 900, Height = 520, Content = composer };
        window.Show();
        try
        {
            Pump(180);
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var toolbar = composer.FindControl<Grid>("ComposerToolbar")!;
            var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
            var toolbarFlow = toolbar.FlowDirection;
            var origin = input.TranslatePoint(new Point(input.Bounds.Width / 2, 12), window)!.Value;
            Require(input.Bounds.Width > 300 && input.IsEffectivelyVisible && input.IsEffectivelyEnabled &&
                window.InputHitTest(origin) is Visual hit && (hit == input || input.IsVisualAncestorOf(hit)),
                "the composer owns the click point");
            window.MouseMove(origin);
            window.MouseDown(origin, MouseButton.Left);
            window.MouseUp(origin, MouseButton.Left);
            Pump(80);
            Require(input.IsFocused && input.Text == arabic && vm.ComposerText == arabic, "the exact Arabic draft is focused");
            End(arabic.Length);
            var start = Caret();
            ShiftEnter();
            var next = Caret();
            var expected = arabic + Environment.NewLine;
            Require(At(expected) && next.Y > start.Y + 1 && presenter.TextLayout.TextLines.Count == 2 &&
                vm.ActiveThread?.ThreadId == first.ThreadId && Unsent(), "Shift+Enter inserts one unsent native line");
            Console.WriteLine($"RTL newline: x={next.X:F1} width={input.Bounds.Width:F1} y={start.Y:F1}->{next.Y:F1}");
            Require(next.X > input.Bounds.Width / 2, "the new Arabic line must start on the right half of the actual editor");

            presenter.PreeditText = "未提交";
            try
            {
                Pump(60);
                Require(input.Text == expected && vm.ComposerText == expected && input.IsFocused &&
                    presenter.PreeditText == "未提交" && Unsent(), "preedit text stays with the native IME");
            }
            finally { presenter.PreeditText = ""; }
            Pump(90);
            Require(At(expected) && Caret().X > input.Bounds.Width / 2, "cancelling preedit keeps the Arabic insertion point");
            window.KeyTextInput("ثم");
            Pump(120);
            Require(At(expected + "ثم") && Caret().X > input.Bounds.Width / 2, "typed prose stays on the right");
            vm.ComposerText = "";
            Pump(120);
            Require(string.IsNullOrEmpty(input.Text) && Caret().X < input.Bounds.Width / 2, "clearing text removes the previous alignment");

            foreach (var text in new[] { "中文", "build " + arabic, "~~~\n" + arabic + "\n~~~", "  " })
            {
                vm.ComposerText = text;
                Pump(100);
                End(text.Length);
                ShiftEnter();
                Require(At(text + Environment.NewLine) && Caret().X < input.Bounds.Width / 2 && Unsent(),
                    "other scripts, mixed prose, fences and whitespace retain default alignment");
            }
            vm.ComposerText = arabic;
            Pump(120);
            End(arabic.Length);
            ShiftEnter();
            Require(Caret().X > input.Bounds.Width / 2, "Arabic is restored before the visit changes");
            vm.ActiveThread = other;
            vm.ComposerText = "plain";
            Pump(130);
            Require(input.Focus(), "focus the second visit");
            End(5);
            ShiftEnter();
            Require(At("plain" + Environment.NewLine) && Caret().X < input.Bounds.Width / 2 &&
                vm.ActiveThread?.ThreadId == other.ThreadId && toolbar.FlowDirection == toolbarFlow &&
                input.FlowDirection == toolbarFlow && Unsent(), "no direction leak to a new draft, toolbar or send action");
            Console.WriteLine("RTL newline: preedit, typing, clearing, mixed drafts and thread switch intact.");

            void End(int length)
            {
                input.CaretIndex = input.SelectionStart = input.SelectionEnd = length;
                Pump(80);
                Require(input.IsFocused && input.CaretIndex == length && input.SelectionStart == input.SelectionEnd,
                    "the editor owns a collapsed caret at the end");
            }
            void ShiftEnter()
            {
                window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
                Pump(140);
            }
            Point Caret()
            {
                var bounds = presenter.CursorRectangle;
                var at = presenter.TranslatePoint(bounds.Position, input)!.Value;
                Require(input.IsFocused && presenter.IsEffectivelyVisible && presenter.CaretIndex == input.CaretIndex &&
                    bounds.Height > 0 && at.X >= 0 && at.X <= input.Bounds.Width &&
                    at.Y >= 0 && at.Y < input.Bounds.Height, "the real presenter reports a visible in-editor caret");
                return at;
            }
            bool At(string text) => input.IsFocused && input.Text == text && vm.ComposerText == text &&
                input.CaretIndex == text.Length && input.SelectionStart == text.Length && input.SelectionEnd == text.Length;
            bool Unsent() => !vm.IsActiveThreadRunning && !vm.HasQueuedPrompts &&
                engine.GetThread(first.ThreadId)!.Turns.Count == 0 && engine.GetThread(other.ThreadId)!.Turns.Count == 0;
        }
        finally { window.Close(); }
    }
}
