using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Retained actual native text control and genuine bound authored owners.
    // Exact source property rebind independent from owner rebind; only
    // synthetic immutable records. No provider or private reflection.
    internal static async Task NativeAuthoredHardBreak539Rebind()
    {
        const string firstRaw = "A  \nB";
        const string secondRaw = "A\\\nB";
        const string shown = "A\nB";
        const string sentinel = "Independent authored raw rebind clipboard.";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("native-hardbreak-rebind", "Fixture", "Retained hard-break control", Selection);
        var peer = engine.CreateThread("native-hardbreak-rebind", "Fixture", "Independent same-raw owner", Selection);
        var other = engine.CreateThread("native-hardbreak-rebind", "Fixture", "Independent different-raw owner", Selection);
        var first = engine.AppendTurn(thread.ThreadId, firstRaw, "Inert original reply.", Selection);
        var second = engine.AppendTurn(peer.ThreadId, firstRaw, "Inert peer reply.", Selection);
        var third = engine.AppendTurn(other.ThreadId, secondRaw, "Inert different-raw reply.", Selection);
        var model = new ChatTurnViewModel(first);
        var peerModel = new ChatTurnViewModel(second);
        var otherModel = new ChatTurnViewModel(third);
        var block = new FindTextBlock
        {
            Classes = { "sentMessageProse" }, ChatPlainText = firstRaw, DataContext = model,
            RenderAuthoredStrikethrough = true, UseChatProseDirection = true,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 13,
            Width = 420
        };
        var window = new Window { Width = 600, Height = 240, Content = block };
        try
        {
            window.Show(); window.Activate();
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated native clipboard.");
            var modifier = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(x => x.Key == Key.C).KeyModifiers == KeyModifiers.Meta
                ? RawInputModifiers.Meta : RawInputModifiers.Control;
            VerifyOwner(model, firstRaw);
            await SelectAndCopy(firstRaw);

            // Exact standalone source-property refresh independent of
            // DataContext. No product data model or persisted record changes.
            block.ChatPlainText = secondRaw;
            VerifyOwner(model, secondRaw);
            await RefuseStaleCopy("same owner different hard-break delimiter");
            await SelectAndCopy(secondRaw);
            block.ChatPlainText = firstRaw;
            VerifyOwner(model, firstRaw);
            await RefuseStaleCopy("same-visible raw ABA return");
            await SelectAndCopy(firstRaw);
            Console.WriteLine("Native authored hardbreak539 rebind guard: real same-visible raw property change retires selection; fresh physical Copy uses replacement raw spelling.");

            // Exercise real authored record binding with three immutable
            // owners: A/B share the exact raw source; C only shares display.
            block.ClearValue(FindTextBlock.ChatPlainTextProperty);
            using var binding = block.Bind(FindTextBlock.ChatPlainTextProperty, new Binding(nameof(ChatTurnViewModel.UserMessageDisplayText)));
            VerifyOwner(model, firstRaw);
            await SelectAndCopy(firstRaw);

            var releasePoint = BeginHeldDrag(out var held);
            block.DataContext = peerModel;
            VerifyOwner(peerModel, firstRaw);
            Require(held.Captured != block && !block.IsSelectingText && block.SelectionStart == block.SelectionEnd,
                "same-visible same-raw owner rebind retires actual old capture before pointer release");
            window.MouseUp(releasePoint, MouseButton.Left, RawInputModifiers.None);
            Pump(80);
            await RefuseStaleCopy("stale physical release on distinct same-raw owner");
            await SelectAndCopy(firstRaw);
            Console.WriteLine("Native authored hardbreak539 rebind held guard: real captured drag is retired before stale release on distinct same-raw owner; fresh physical Copy remains exact.");

            block.DataContext = otherModel;
            VerifyOwner(otherModel, secondRaw);
            await RefuseStaleCopy("different owner with same display and different raw source");
            await SelectAndCopy(secondRaw);
            block.DataContext = model;
            VerifyOwner(model, firstRaw);
            await RefuseStaleCopy("original-owner same-display raw ABA return");
            await SelectAndCopy(firstRaw);
            Require(engine.GetThread(thread.ThreadId)?.Turns is [var saved] && saved == first && model.Record == first &&
                engine.GetThread(peer.ThreadId)?.Turns is [var savedPeer] && savedPeer == second && peerModel.Record == second &&
                engine.GetThread(other.ThreadId)?.Turns is [var savedOther] && savedOther == third && otherModel.Record == third,
                "actual native rebind guards never modify original synthetic source records or authored owners");
            Console.WriteLine("Native authored hardbreak539 rebind accepted: exact same-visible raw A-B-A and same-raw owner changes clear old selection; fresh physical Copy restores each exact raw delimiter and immutable sources.");

            Point BeginHeldDrag(out IPointer held)
            {
                IPointer? pointer = null;
                EventHandler<PointerPressedEventArgs> observe = (_, args) => pointer = args.Pointer;
                block.AddHandler(InputElement.PointerPressedEvent, observe, handledEventsToo: true);
                var start = PointAt(shown.Length - 1, trailing: true);
                var end = PointAt(0);
                try
                {
                    // Different physical line from the preceding focus click.
                    window.MouseMove(start);
                    window.MouseDown(start, MouseButton.Left);
                    window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                    Pump(80);
                }
                finally { block.RemoveHandler(InputElement.PointerPressedEvent, observe); }
                held = pointer ?? throw new InvalidOperationException("No actual pointer press observed.");
                Require(held.Captured == block && block.IsSelectingText && block.SelectionStart != block.SelectionEnd,
                    "actual held pointer drag owns native selection capture before rebind");
                return end;
            }

            Point PointAt(int offset, bool trailing = false)
            {
                var caret = block.TextLayout.HitTestTextPosition(offset);
                var point = block.TranslatePoint(new Point(block.Padding.Left + (trailing ? caret.Right - .1 : caret.Left + .1),
                    block.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached authored block.");
                Require(ReferenceEquals(window.InputHitTest(point), block), "actual native authored text receives pointer hit");
                return point;
            }

            void VerifyOwner(ChatTurnViewModel owner, string raw)
            {
                WaitFor(() => window.IsActive && ReferenceEquals(window.Content, block) && ReferenceEquals(block.DataContext, owner) &&
                    block.IsEffectivelyVisible && block.ChatPlainText == raw && block.Text == shown &&
                    block.TextLength == shown.Length && block.Bounds is { Width: > 0, Height: > 0 },
                    "the same native control displays exact current authored model and raw value");
            }

            async Task SelectAndCopy(string raw)
            {
                var point = PointAt(0);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                Pump(80);
                Require(block.IsFocused, "actual retained text surface owns keyboard");
                KeyStroke(Key.A, PhysicalKey.A);
                Require(Math.Min(block.SelectionStart, block.SelectionEnd) == 0 &&
                    Math.Max(block.SelectionStart, block.SelectionEnd) == shown.Length && block.CopyText() == raw,
                    "physical Select All uses exact current raw source");
                await clipboard.SetTextAsync(sentinel);
                KeyStroke(Key.C, PhysicalKey.C);
                Require(await clipboard.TryGetTextAsync() == raw, "fresh actual physical Copy writes exact current raw spelling");
            }

            async Task RefuseStaleCopy(string reason)
            {
                Require(block.SelectionStart == block.SelectionEnd && block.CopyText().Length == 0,
                    "old native selection is retired on " + reason);
                await clipboard.SetTextAsync(sentinel);
                Require(block.IsFocused, "retained same native text surface still owns keyboard after rebind");
                KeyStroke(Key.C, PhysicalKey.C);
                Require(await clipboard.TryGetTextAsync() == sentinel,
                    "actual Copy with retired selection cannot expose new source on " + reason);
            }

            void KeyStroke(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, modifier, physical, null);
                window.KeyRelease(key, modifier, physical, null);
                Pump(80);
            }
        }
        finally { window.Close(); }
    }
}
