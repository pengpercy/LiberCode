using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static async Task NativeAuthoredStrikeCopy()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string rawDisplay = "/review Cost ~5 and ~~gone~~ in an answer. Then ~~gone~~ again.\r\n" +
            "Do not transform `~~inline~~`, ~single~, or [literal](./fixture.cs).\r\n" +
            "```sh\r\nprintf '~~fenced~~'\r\n```\r\nLast literal unmatched ~~remainder";
        const string visible = "/review Cost ~5 and gone in an answer. Then gone again.\r\n" +
            "Do not transform `~~inline~~`, ~single~, or [literal](./fixture.cs).\r\n" +
            "```sh\r\nprintf '~~fenced~~'\r\n```\r\nLast literal unmatched ~~remainder";
        const string raw = rawDisplay + "\r\n \t";
        const string sentinel = "authored clipboard untouched";
        const string unsent = "Pinned native fixture unsent draft";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("authored-safe-pair", "Fixture", "Authored strike and raw copy", Selection);
        var turn = engine.AppendTurn(thread.ThreadId, raw, "An independent inert response.", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId), ComposerText = unsent };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 1120, Height = 680, Content = timeline };
        try
        {
            window.Show(); window.Activate();
            StackPanel? group = null;
            WaitFor(() => (group = timeline.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(p =>
                p.Classes.Contains("userMessageGroup") && p.DataContext is ChatTurnViewModel model &&
                model.Record.TurnId == turn.TurnId)) is { IsEffectivelyVisible: true }, "real authored bubble mounts the exact original owner/turn");
            var owner = group!;
            var bubble = owner.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "SearchUserMessage");
            var block = owner.GetVisualDescendants().OfType<FindTextBlock>().Single(control => control.Classes.Contains("sentMessageProse"));
            var rail = owner.GetVisualDescendants().OfType<StackPanel>().Single(control => control.Classes.Contains("userMessageActions"));
            var copyAction = rail.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "CopyScheduledPrompt");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated headless clipboard.");
            var shortcut = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(x => x.Key == Key.C);
            var copyModifier = shortcut.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Require(block.IsEffectivelyVisible && block.Bounds.Width > 0 && block.ChatPlainText == rawDisplay &&
                !block.GetVisualDescendants().Any(child => child is MarkdownBody) &&
                block.Inlines?.OfType<InlineUIContainer>().Any() != true && Unchanged(),
                "the mounted authored command source stays raw and no markup control creates a route");
            Console.WriteLine("Native authored strike preflight: exact raw command, actual sent prose and explicit Copy rail mounted.");
            var displayed = block.Text ?? block.Inlines?.Text;
            Require(displayed == visible && StrikeRuns().Select(run => run.Text).SequenceEqual(["gone", "gone"]),
                "W1208 red: only two safe paired authored double-tilde spans hide their delimiters and render actual struck Runs");
            Require(block.Inlines?.OfType<InlineUIContainer>().Any() != true &&
                displayed!.Contains("`~~inline~~`", StringComparison.Ordinal) &&
                displayed.Contains("printf '~~fenced~~'", StringComparison.Ordinal) &&
                displayed.Contains("~single~", StringComparison.Ordinal) &&
                displayed.EndsWith("unmatched ~~remainder", StringComparison.Ordinal),
                "all code/unmatched/single tilde source remains literal with no embedded route or Markdown parser");

            var first = visible.IndexOf("gone", StringComparison.Ordinal);
            var second = visible.IndexOf("gone", first + 4, StringComparison.Ordinal);
            Require(await DragCopy(first, first + 4) == "~~gone~~",
                "selecting the full displayed strike restores both source markers");
            Require(await DragCopy(second + 1, second + 3) == "on",
                "strictly interior selection copies the exact source slice and no markers");
            Require(await DragCopy(second + 4, second) == "~~gone~~",
                "reverse selection of the second displayed full strike emits the correct distinct source pair");

            await clipboard.SetTextAsync(sentinel);
            window.MouseMove(Center(bubble, window));
            WaitFor(() => rail.Opacity > 0.95 && copyAction.IsEffectivelyVisible && copyAction.IsEffectivelyEnabled,
                "pointer hover reveals the real existing explicit message Copy");
            Click(window, copyAction);
            Require(await clipboard.TryGetTextAsync() == raw && Unchanged(),
                "explicit native Copy always returns exact original string including all markers, spaces and CRLF");

            vm.OpenThreadFindCommand.Execute(null);
            var find = timeline.FindControl<TextBox>("ThreadFindField")!;
            WaitFor(() => find.IsEffectivelyVisible && find.IsFocused, "the actual native thread Find editor owns focus");
            window.KeyTextInput("gone");
            WaitFor(() => !vm.IsThreadFindPending && vm.HasThreadFindMatches && vm.ThreadFindCount == "1/2",
                "real thread Find counts two repeated struck labels");
            var findSpans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
            Require(findSpans.Invoke(block, null) is ValueTuple<int, int>[] spans &&
                spans.SequenceEqual(new[] { (first, 4), (second, 4) }),
                "the native painted Find offsets target the two exact displayed labels, not the hidden markers");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            WaitFor(() => vm.ThreadFindCount == "2/2" && Unchanged(),
                "physical Enter advances to the second matching label without mutating the raw source");
            Console.WriteLine("Native authored strike accepted: exactly two visual pairs, original whole/partial/explicit copy and mapped native Find kept.");

            IEnumerable<Run> StrikeRuns() => (block.Inlines?.OfType<Run>() ?? Enumerable.Empty<Run>())
                .Where(run => run.TextDecorations == TextDecorations.Strikethrough);
            bool Unchanged() => engine.GetThread(thread.ThreadId)?.Turns is [var saved] &&
                saved.TurnId == turn.TurnId && saved.UserMessage == raw && vm.ComposerText == unsent &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.QueuedPrompts.Count == 0;

            async Task<string?> DragCopy(int start, int end)
            {
                await clipboard.SetTextAsync(sentinel);
                // Wait beyond the framework click-count window before a repeated
                // gesture, so this is always a plain drag, never a word selection.
                Pump(520);
                var from = At(start);
                var to = At(end);
                window.MouseMove(from);
                window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(to, RawInputModifiers.LeftMouseButton);
                window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
                Pump(70);
                Require(block.IsFocused && Math.Min(block.SelectionStart, block.SelectionEnd) == Math.Min(start, end) &&
                    Math.Max(block.SelectionStart, block.SelectionEnd) == Math.Max(start, end),
                    "physical drag selects the exact displayed range before copying");
                window.KeyPress(Key.C, copyModifier, PhysicalKey.C, null);
                window.KeyRelease(Key.C, copyModifier, PhysicalKey.C, null);
                Pump(80);
                return await clipboard.TryGetTextAsync();
            }

            Point At(int offset)
            {
                var caret = block.TextLayout.HitTestTextPosition(offset);
                var point = new Point(block.Padding.Left + caret.Left + (offset == 0 ? 1 : -0.5),
                    block.Padding.Top + caret.Center.Y);
                return block.TranslatePoint(point, window) ?? throw new InvalidOperationException("Detached native authored prose.");
            }
        }
        finally { window.Close(); }
    }
}
