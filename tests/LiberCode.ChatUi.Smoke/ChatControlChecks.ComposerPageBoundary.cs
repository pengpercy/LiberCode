using System.Reflection;
using Avalonia;
using Avalonia.Controls;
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
    internal static void ComposerPageBoundary()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("page-boundary-fixture", "Fixture", "Page boundary", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var window = new MainWindow { Width = 1100, Height = 680, DataContext = workspace };
        window.Show();
        try
        {
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var outer = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            outer.Content = new Border { Height = 2600 };
            workspace.ComposerText = string.Join('\n', Enumerable.Range(1, 80).Select(i => $"Draft line {i}"));
            Pump(300);
            var inner = editor.GetVisualDescendants().OfType<ScrollViewer>().First();
            Require(editor.Focus() && inner.ScrollBarMaximum.Y > 300 && outer.ScrollBarMaximum.Y > 800,
                "the real composer and timeline can both scroll");
            var policy = (TimelineFollowPolicy)typeof(MessagesTimeline).GetField("_follow",
                BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(timeline)!;
            policy.Navigate();
            outer.Offset = new Vector(0, 650);
            editor.CaretIndex = 0;
            inner.Offset = default;
            Pump(120);
            var before = outer.Offset.Y;
            Press(Key.PageDown);
            Near(outer.Offset.Y, before, "away from its bottom the native composer keeps PageDown");
            Require(inner.Offset.Y > 0, "PageDown moved the native text editor");

            editor.CaretIndex = editor.Text!.Length;
            inner.Offset = new Vector(0, inner.ScrollBarMaximum.Y);
            Pump(100);
            before = outer.Offset.Y;
            Press(Key.PageUp);
            Near(outer.Offset.Y, before, "away from its top the native composer keeps PageUp");
            Require(inner.Offset.Y < inner.ScrollBarMaximum.Y, "PageUp moved the native text editor");

            editor.CaretIndex = 0;
            inner.Offset = default;
            Pump(100);
            before = outer.Offset.Y;
            Press(Key.PageUp);
            Require(outer.Offset.Y < before - 100,
                "at the top PageUp moves the conversation without moving focus");
            Require(editor.IsFocused && editor.CaretIndex == 0, "handing off to the timeline keeps the editor focus and caret");

            editor.CaretIndex = editor.Text!.Length;
            inner.Offset = new Vector(0, inner.ScrollBarMaximum.Y);
            Pump(100);
            before = outer.Offset.Y;
            Press(Key.PageDown);
            Require(outer.Offset.Y > before + 100,
                "at the bottom PageDown moves the conversation without sending a message");
            Require(editor.IsFocused && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "paging does not send or unfocus the draft");

            before = outer.Offset.Y;
            Press(Key.PageDown, RawInputModifiers.Shift);
            Near(outer.Offset.Y, before, "modified PageDown is not handed off");

            void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                var physical = key == Key.PageDown ? PhysicalKey.PageDown : PhysicalKey.PageUp;
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Pump(330);
            }
        }
        finally { window.Close(); }
    }
}
