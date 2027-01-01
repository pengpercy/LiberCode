using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen packages/shared/src/markdownPipeline.test.ts:539, lines 541-550.
    // Native authored prompt display only: no provider, files, URLs or real database.
    internal static async Task NativeAuthoredHardBreak539()
    {
        const string outline = "Plan\n   Step one\n   Step two\n        Detail a\n        Detail b";
        const string tabs = "Plan\n\tTabbed\n \t Mixed";
        const string raw = "Plan  \n   After a hard break\\\n   and an escaped one";
        const string visible = "Plan\n   After a hard break\n   and an escaped one";
        const string query = "escaped one";
        const string unsent = "Independent native authored fixture draft.";
        const string sentinel = "Isolated authored clipboard sentinel.";

        await Check(outline, outline, normalizeCrlfForControl: false, isTarget: false);
        await Check(outline.Replace("\n", "\r\n", StringComparison.Ordinal), outline,
            normalizeCrlfForControl: true, isTarget: false);
        await Check(tabs, tabs, normalizeCrlfForControl: false, isTarget: false);
        Console.WriteLine("Native authored hardbreak539 controls: actual frozen LF and CRLF outline plus mixed-tab indentation, exact selected owner, raw whole-message Copy and immutable drafts.");
        await Check(raw, visible, normalizeCrlfForControl: false, isTarget: true);

        async Task Check(string source, string expected, bool normalizeCrlfForControl, bool isTarget)
        {
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("native-authored-hardbreak539", "Fixture", "Authored prompt whitespace", Selection);
            var turn = engine.AppendTurn(thread.ThreadId, source, "Independent inert response.", Selection);
            var vm = new MainWindowViewModel(engine, staticPreview: true)
            {
                ActiveThread = engine.GetThread(thread.ThreadId), ComposerText = unsent
            };
            var timeline = new MessagesTimeline { DataContext = vm };
            var window = new Window { Width = 1120, Height = 740, Content = timeline, DataContext = vm };
            try
            {
                window.Show();
                window.Activate();
                StackPanel? group = null;
                WaitFor(() => (group = timeline.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(parent =>
                    parent.Classes.Contains("userMessageGroup") && parent.DataContext is ChatTurnViewModel owner &&
                    owner.Record.TurnId == turn.TurnId)) is { IsEffectivelyVisible: true },
                    "actual settled authored user bubble mounts exact source owner");
                var owner = group ?? throw new InvalidOperationException("Exact native authored group was not mounted.");
                var bubble = owner.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "SearchUserMessage");
                var block = owner.GetVisualDescendants().OfType<FindTextBlock>().Single(control => control.Classes.Contains("sentMessageProse"));
                var rail = owner.GetVisualDescendants().OfType<StackPanel>().Single(control => control.Classes.Contains("userMessageActions"));
                var copyAction = rail.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "CopyScheduledPrompt");
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated native clipboard.");
                var copyModifier = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(x => x.Key == Key.C).KeyModifiers == KeyModifiers.Meta
                    ? RawInputModifiers.Meta : RawInputModifiers.Control;
                WaitFor(() => block.ChatPlainText == source && block.IsEffectivelyVisible && block.Bounds.Width > 0 && block.Bounds.Height > 0,
                    "actual original authored text and native layout are mounted");
                Require(ReferenceEquals(block.DataContext, owner.DataContext) &&
                    owner.DataContext is ChatTurnViewModel model && model.Record.TurnId == turn.TurnId && model.UserMessageDisplayText == source &&
                    !block.GetVisualDescendants().Any(child => child is MarkdownBody) &&
                    block.Inlines?.OfType<InlineUIContainer>().Any() != true && Unchanged(),
                    "actual ordinary authored text, exact owner and raw source, no embedded link or MarkdownBody route");
                var displayed = block.Text ?? block.Inlines?.Text ?? throw new InvalidOperationException("Native authored text is missing.");
                Require(block.TextLength == displayed.Length && block.TextLayout.HitTestTextPosition(0).Height > 0,
                    "exact actual measured authored text geometry exists");

                // Explicit whole-message Copy is the existing native rail action.
                await clipboard.SetTextAsync(sentinel);
                window.MouseMove(Center(bubble, window));
                WaitFor(() => rail.Opacity > .95 && copyAction.IsEffectivelyVisible && copyAction.IsEffectivelyEnabled,
                    "real hover exposes exact existing whole-message Copy action");
                Press(copyAction);
                Require(await clipboard.TryGetTextAsync() == source && Unchanged(),
                    "physical explicit whole-message Copy keeps exact original indentation, breaks and source bytes");

                if (!isTarget)
                {
                    Require((normalizeCrlfForControl ? displayed.Replace("\r\n", "\n", StringComparison.Ordinal) : displayed) == expected,
                        "frozen ordinary outline or tab baseline keeps exact displayed indentation");
                    return;
                }

                // Exercise existing physical native selection and Copy even on OLD.
                // Endpoints are based on ACTUAL mounted display; raw clipboard is fixed.
                var caret = block.TextLayout.HitTestTextPosition(0);
                var textPoint = block.TranslatePoint(new Point(block.Padding.Left + caret.Left + 1,
                    block.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached authored text.");
                window.MouseMove(textPoint);
                WaitFor(() => !copyAction.IsPointerOver && !ToolTip.GetIsOpen(copyAction),
                    "physical departure from exact Copy button closes its real tooltip");
                Require(ReferenceEquals(window.InputHitTest(textPoint), block), "real pointer hits original authored text surface after tooltip dismissal");
                window.MouseDown(textPoint, MouseButton.Left); window.MouseUp(textPoint, MouseButton.Left);
                Pump(80);
                Require(block.IsFocused, "physical pointer focuses actual native authored text");
                KeyStroke(Key.A, PhysicalKey.A, copyModifier);
                Pump(80);
                Require(block.IsFocused && Math.Min(block.SelectionStart, block.SelectionEnd) == 0 &&
                    Math.Max(block.SelectionStart, block.SelectionEnd) == displayed.Length && block.CopyText() == source,
                    "physical Select All spans exact native layout and restores original hard-break spelling");
                await clipboard.SetTextAsync(sentinel);
                KeyStroke(Key.C, PhysicalKey.C, copyModifier);
                Pump(80);
                Require(await clipboard.TryGetTextAsync() == source && Unchanged(), "actual selection Copy preserves exact authored source");
                block.SelectionStart = block.SelectionEnd = 0;

                vm.OpenThreadFindCommand.Execute(null);
                var field = timeline.FindControl<TextBox>("ThreadFindField") ?? throw new InvalidOperationException("Missing real Thread Find field.");
                WaitFor(() => field.IsEffectivelyVisible && field.IsFocused, "real native Thread Find field owns focus");
                window.KeyTextInput(query);
                WaitFor(() => field.IsEffectivelyVisible && field.Text == query && vm.IsThreadFindOpen &&
                    vm.ThreadFindQuery == query && vm.ThreadFindHighlightQuery == query && block.FindQuery == query &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && ReferenceEquals(block.DataContext, owner.DataContext) &&
                    block.IsEffectivelyVisible && !vm.IsThreadFindPending && vm.ThreadFindCount == "1/1" &&
                    vm.ActiveThreadFindHit is { IsUser: true, Occurrence: 0, AttachmentIndex: null, NativeSteerIndex: null } hit &&
                    hit.TurnId == turn.TurnId && hit.Offset == source.IndexOf(query, StringComparison.Ordinal),
                    "actual native Find locates exact original authored query after both hard-break markers");
                var displayOffset = displayed.IndexOf(query, StringComparison.Ordinal);
                Require(displayOffset >= 0 && block.FindSpans().SequenceEqual([(displayOffset, query.Length)]) &&
                    block.TextLayout.HitTestTextPosition(displayOffset).Height > 0 && Unchanged(),
                    "actual rendered Find span targets measured displayed query rather than raw marker positions");
                vm.CloseThreadFindCommand.Execute(null);
                Require(Unchanged(), "exact original settled turn, same owner, draft and queue remain intact");
                Console.WriteLine("Native authored hardbreak539 preflight: exact mounted frozen hard-break source, raw explicit and selected Copy, native Find measured actual post-break query, no link/route and unchanged transcript/draft.");
                if (displayed == source && displayed.Contains("break\\\n", StringComparison.Ordinal))
                    Console.WriteLine("Native authored hardbreak539 old outcome: exact native authored raw display exposes two trailing spaces and the escaped line-break backslash.");
                Require(displayed == expected,
                    "Native authored hardbreak539 semantic gap: standalone authored hard breaks must hide only their delimiters while preserving all leading indentation.");
                Console.WriteLine("Native authored hardbreak539 accepted: exact frozen authored hard-break display and three indentation controls; physical raw Copy and actual source/display Find remain exact.");

                bool Unchanged() => engine.GetThread(thread.ThreadId)?.Turns is [var saved] && saved.TurnId == turn.TurnId &&
                    saved.UserMessage == source && vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == unsent && vm.QueuedPrompts.Count == 0;
                void KeyStroke(Key key, PhysicalKey physical, RawInputModifiers modifier)
                {
                    window.KeyPress(key, modifier, physical, null);
                    window.KeyRelease(key, modifier, physical, null);
                }
                void Press(Button button)
                {
                    Point? at = null;
                    WaitFor(() =>
                    {
                        if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || button.Bounds.Width <= 0 || button.Bounds.Height <= 0) return false;
                        foreach (var y in new[] { .5, .25, .75 })
                        foreach (var x in new[] { .5, .25, .75 })
                            if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is { } point &&
                                window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)))
                            { at = point; return true; }
                        return false;
                    }, "actual currently mounted Copy button owns physical pointer hit");
                    window.MouseMove(at!.Value); window.MouseDown(at.Value, MouseButton.Left); window.MouseUp(at.Value, MouseButton.Left); Pump(120);
                }
            }
            finally { window.Close(); }
        }
    }
}
