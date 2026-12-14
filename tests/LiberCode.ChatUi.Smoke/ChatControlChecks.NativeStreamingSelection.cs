using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeStreamingSelection()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("selection", "Fixture", "Live selection", Selection);
        var record = engine.AppendTurn(thread.ThreadId, "Question", "", Selection,
            execution: new(Selection, null, null, Status: ThreadStatus.Running));
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var live = vm.ActiveTurns.Single();
        live.IsLive = true;
        live.StreamingText = "Before the selected text after.";
        var timeline = new MessagesTimeline { DataContext = vm };
        var draft = new TextBox { Text = "Not the answer" };
        DockPanel.SetDock(draft, Dock.Bottom);
        var window = new Window { Width = 1040, Height = 720, Content = new DockPanel { Children = { draft, timeline } } };
        window.Show();
        try
        {
            Pump(280);
            var body = timeline.GetVisualDescendants().OfType<MarkdownBody>()
                .Single(b => b.Name == "StreamingAssistantMessage" && b.IsEffectivelyVisible);
            FindTextBlock[] Blocks() => body.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(b => b.IsEffectivelyVisible).ToArray();
            FindTextBlock Current() => Blocks().Single();
            var clipboard = window.Clipboard!;
            var keys = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(k => k.Key == Key.C)
                .KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            var original = Current();
            var anchor = PointAt(original, 11);
            var extent = PointAt(original, 24);
            window.MouseMove(anchor);
            window.MouseDown(anchor, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(extent, RawInputModifiers.LeftMouseButton);
            window.MouseUp(extent, MouseButton.Left, RawInputModifiers.None);
            Pump(60);
            Require(original.IsFocused && original.SelectedText == "selected text", "native mouse selected the intended quote");
            Update(live.StreamingText + " Still streaming.");
            Require(Current().IsFocused && Current().SelectedText == "selected text", "live delta keeps the focused native text selection");
            Update("An inserted paragraph. Before the selected text after.");
            Require(Current().SelectionStart == 34 && Current().SelectionEnd == 47 && Copy() == "selected text",
                "copy follows the relocated unique selection, not its previous UTF-16 positions");

            Update("left quote two");
            Select(5, 10);
            Update("left quote one; other quote two; left quote two");
            Require(Current().SelectionStart == 38 && Current().SelectionEnd == 43 && Copy() == "quote",
                "both context sides disambiguate the matching repeated quote");

            Update("quote");
            Select(0, 5);
            Update("quote / quote");
            Require(!Current().CanCopy, "repeated text cannot be restored by its old offsets alone");

            Update("~~~txt\nExample:\nif (ready) {\n    run();\n}\nDone.\n~~~");
            Select(9, 9 + "if (ready) {\n    run();\n}".Length);
            Update("~~~txt\nExample:\nif (ready) {\n\trun();\n}\nDone.\n~~~");
            Require(Copy() == "if (ready) {\n\trun();\n}", "normalized offsets map back to actual visible code whitespace");

            Update("😀 alpha beta");
            Select(8, 3);
            Update("😀 alpha beta plus");
            Require(Copy() == "alpha", "reverse selection after a surrogate pair survives a live delta");
            Current().DetachedFromVisualTree += (_, _) => draft.Focus();
            Update("😀 alpha beta plus more");
            Require(draft.IsFocused && !Current().CanCopy, "focus handed off during detach is never reclaimed by the stream");
            Update("😀 alpha beta plus more again");
            Require(draft.IsFocused && draft.Text == "Not the answer", "later deltas cannot interrupt a focused input");

            Update("First\n\nSecond");
            var first = Blocks().First();
            Require(first.Focus(), "first paragraph accepts keyboard focus");
            var all = Application.Current!.PlatformSettings!.HotkeyConfiguration.SelectAll.First(k => k.Key == Key.A)
                .KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.A, all, PhysicalKey.A, null);
            window.KeyRelease(Key.A, all, PhysicalKey.A, null);
            Pump(50);
            Require(Blocks().Length == 2 && Blocks().All(b => b.CanCopy), "fixture selects across two rendered blocks");
            Update("First\n\nSecond more");
            Require(Blocks().All(b => !b.CanCopy), "a multiblock selection never shrinks to an unrelated single quote");

            Update("same reply");
            Select(0, 4);
            body.SetCurrentValue(MarkdownBody.TurnProperty, new ChatTurnViewModel(record) { IsLive = true, StreamingText = "same reply" });
            Pump(90);
            Require(!Current().CanCopy && !Current().IsFocused && engine.GetThread(thread.ThreadId)!.Turns.Count == 1,
                "container recycling does not restore selection on another turn object even for identical text");

            void Update(string text)
            {
                live.StreamingText = text;
                Pump(90);
                Require(body.SourceText == text && body.IsEffectivelyVisible && ReferenceEquals(body.Turn, live),
                    "the original mounted live assistant receives the next delta");
            }

            void Select(int start, int end)
            {
                var block = Current();
                Require(block.Focus(), "realized live text accepts focus");
                block.SelectionStart = start;
                block.SelectionEnd = end;
                Require(block.CanCopy, "the next source selection is nonempty");
            }

            string? Copy()
            {
                Require(Current().IsFocused, "the selected block owns the copy shortcut");
                clipboard.SetTextAsync("before native copy").GetAwaiter().GetResult();
                window.KeyPress(Key.C, keys, PhysicalKey.C, null);
                window.KeyRelease(Key.C, keys, PhysicalKey.C, null);
                Pump(55);
                return clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            }

            Point PointAt(FindTextBlock block, int index)
            {
                var caret = block.TextLayout.HitTestTextPosition(index);
                return block.TranslatePoint(new Point(block.Padding.Left + caret.Left + 0.5,
                    block.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached selection target.");
            }
        }
        finally { window.Close(); }
        Console.WriteLine("Live text selection: native drag, exact relocated copy, ambiguity and focus guards.");
    }
}
